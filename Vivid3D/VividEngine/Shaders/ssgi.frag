#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;      // Scene Color (Unit 0)
uniform sampler2D uDepthMap;     // G-Buffer Depth (Unit 1)
uniform sampler2D uNormalMap;    // G-Buffer Normals (Unit 2)
uniform sampler2D uAlbedoMap;    // G-Buffer Clean Albedo (Unit 3)

uniform sampler2D uVelocityMap;   // G-Buffer Velocity (Unit 5)
uniform sampler2D uPrevGI;        // Previous Frame blurred GI (Unit 6)
uniform sampler2D uDepthPyramid;  // Depth Pyramid (Unit 4)

uniform mat4  uProjection;
uniform mat4  uInvProjection;
uniform mat4  uView;

uniform float uIntensity = 1.0;
uniform int   uMaxSteps = 16;     // Reduced for speed
uniform float uThickness = 0.05; 
uniform float uStepSize = 0.2;     // Increased for speed
uniform int   uRayCount = 4;      // Greatly reduced (Temporal filter handles the rest)
uniform int   uFrameCount;

uniform float uNear;
uniform float uFar;

// Tighter thresholds to prevent "bloom" look on bright tiles
const float DEPTH_THRESHOLD = 0.05; 
const float NORMAL_THRESHOLD = 0.95;

const float PI = 3.14159265359;
const float MAX_RAY_DIST = 10.0;  

float linearizeDepth(float d) {
    return (2.0 * uNear * uFar) / (uFar + uNear - (d * 2.0 - 1.0) * (uFar - uNear));
}

float IGN(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

vec3 hemisphereSample(vec3 normal, int index, float jitter) {
    float h = fract(float(index) * 0.61803398875 + jitter);
    float h2 = fract(float(index) * 0.75487766624 + jitter);
    
    float theta = 6.283185 * h;
    float phi = acos(sqrt(max(h2, 0.001)));
    
    vec3 localRay = vec3(sin(phi) * cos(theta), sin(phi) * sin(theta), cos(phi));
    vec3 up = abs(normal.z) < 0.999 ? vec3(0, 0, 1) : vec3(1, 0, 0);
    vec3 tangent = normalize(cross(up, normal));
    vec3 bitangent = cross(normal, tangent);
    
    return normalize(tangent * localRay.x + bitangent * localRay.y + normal * localRay.z);
}

vec3 getViewPos(vec2 uv) {
    float depth = texture(uDepthMap, uv).r;
    // Map screen UV (0=top) to NDC (1=top)
    vec4 ndc = vec4(uv.x * 2.0 - 1.0, (1.0 - uv.y) * 2.0 - 1.0, depth * 2.0 - 1.0, 1.0);
    vec4 viewPos = uInvProjection * ndc;
    return viewPos.xyz / viewPos.w;
}

void main() {
    float rawDepth = texture(uDepthMap, vTexCoord).r;
    if (rawDepth >= 1.0) {
        FragColor = vec4(0.0, 0.0, 0.0, 1.0);
        return;
    }

    vec3 normalWorld = texture(uNormalMap, vTexCoord).rgb;
    if (length(normalWorld) < 0.01) discard;
    vec3 normalView = normalize(mat3(uView) * normalize(normalWorld));

    vec3 originView = getViewPos(vTexCoord);
    
    // MEGA-PUNCH: We no longer multiply by albedo here. 
    // We calculate PURE IRRADIANCE (light energy) to keep colors vibrant.

    float jitter = IGN(gl_FragCoord.xy + float(uFrameCount % 100));

    vec2 velocity = texture(uVelocityMap, vTexCoord).rg;
    vec2 prevUV = vTexCoord - vec2(velocity.x, -velocity.y); 
    
    vec3 indirectIrradiance = vec3(0.0);

    for (int i = 0; i < uRayCount; i++) {
        vec3 rayDirView = hemisphereSample(normalView, i, jitter);
        float t = uStepSize * (0.5 + jitter); 
        
        // Increased bias to prevent self-intersection "bloom" on white tiles
        vec3 rayOrigin = originView + normalView * 0.1; 
        
        for (int s = 0; s < uMaxSteps; s++) {
            vec3 currentPosView = rayOrigin + rayDirView * t;
            vec4 screenPos = uProjection * vec4(currentPosView, 1.0);
            if (screenPos.w <= 0.0) break;
            screenPos.xyz /= screenPos.w;
            vec2 uv = screenPos.xy * 0.5 + 0.5;
            uv.y = 1.0 - uv.y; 
            
            if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0) break;

            // HI-Z ACCELERATION: Check mip 2 of the pyramid for coarse depth
            // If the ray is very far from the closest point in this region, LEAP!
            float hiRawDepth = textureLod(uDepthPyramid, uv, 2.0).r;
            float hiLinearDepth = linearizeDepth(hiRawDepth);
            float currentLinearDepth = -currentPosView.z; 

            if (currentLinearDepth < hiLinearDepth - 0.2) {
                t += max(uStepSize, (hiLinearDepth - currentLinearDepth) * 0.5);
                continue; 
            }

            float sampledRawDepth = texture(uDepthMap, uv).r;
            float sampledLinearDepth = linearizeDepth(sampledRawDepth);

            if (currentLinearDepth > sampledLinearDepth) {
                float distToSurface = currentLinearDepth - sampledLinearDepth;
                if (distToSurface < uThickness) {
                    vec3 hitColor = texture(texture0, uv).rgb;
                    
                    // ENERGY BOOST: Increase attenuation reach
                    float attenuation = clamp(1.0 - (t / MAX_RAY_DIST), 0.0, 1.0);
                    attenuation = pow(attenuation, 2.0); // Natural quadratic falloff
                    
                    indirectIrradiance += hitColor * attenuation;
                    break;
                }
            }
            
            t += uStepSize;
            if (t > MAX_RAY_DIST) break;
        }
    }

    // Average and Boost
    vec3 currentGI = (indirectIrradiance) / float(uRayCount);
    
    // SATURATION PUNCH: Boost the color intensity of the indirect light
    currentGI *= 2.0; 
    currentGI = clamp(currentGI, 0.0, 8.0);

    // TEMPORAL REPROJECTION
    vec3 historyGI = texture(uPrevGI, prevUV).rgb;
    
    float valid = 1.0;
    if (prevUV.x < 0.0 || prevUV.x > 1.0 || prevUV.y < 0.0 || prevUV.y > 1.0) valid = 0.0;
    
    float centerLinDepth = linearizeDepth(rawDepth);
    float historyRawDepth = texture(uDepthMap, prevUV).r;
    float historyLinDepth = linearizeDepth(historyRawDepth);
    if (abs(centerLinDepth - historyLinDepth) > 0.3) valid = 0.0; 

    float alpha = mix(1.0, 0.92, valid); // Slightly lower persistence for more responsiveness
    vec3 finalGI = mix(currentGI, historyGI, alpha);

    FragColor = vec4(finalGI, 1.0);
}
