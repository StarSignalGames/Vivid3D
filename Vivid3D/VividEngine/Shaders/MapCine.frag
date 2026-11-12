#version 330 core
out vec4 FragColor;

in vec2 TexCoord;
in vec4 Color;
in vec2 WorldPos;

uniform sampler2D texture0;
uniform sampler2D uShadowMap;
uniform sampler2D uNormalMap;
uniform sampler2D uDepthMap;
uniform sampler2D uSpecularMap;
uniform sampler2D uEmissiveMap;
uniform sampler2D uCookieMap;
uniform int uDebugExport; // 0=None, 1=Color, 2=Normal, 3=Depth, 4=Shadow, 5=Specular, 6=Emissive, 7=Cookie
uniform vec3 uAmbientColor;

uniform vec2 uLightPos;
uniform float uLightRange;
uniform vec3 uLightColor;
uniform float uLightIntensity;
uniform int uLightType; // 0 = Point, 1 = Spot
uniform float uLightDirection; // Degrees
uniform float uSpotAngle; // Degrees

uniform vec2 uMapSize;
uniform int uShadowEnabled;
uniform int uReceiveShadows;
uniform float uShadowSoftness;
uniform int uInfiniteShadows;
uniform float uShadowLength;

uniform float uLightZ;
uniform float uBaseZ;
uniform float uTime;

float hash(vec2 p)
{
    return fract(sin(dot(p, vec2(12.9898, 78.233))) * 43758.5453);
}

vec2 hash2(vec2 p)
{
    return fract(sin(vec2(dot(p, vec2(127.1, 311.7)), dot(p, vec2(269.5, 183.3)))) * 43758.5453);
}

// Light FX
uniform int uFlickerEnabled;
uniform float uFlickerIntensity;
uniform int uPulseEnabled;
uniform float uPulseIntensity;
uniform int uCookieEnabled;

void main()
{
    vec4 texColor = texture(texture0, TexCoord) * Color;
    if (texColor.a < 0.01) discard;

    if (uDebugExport == 1) // Color
    {
        FragColor = texColor;
        return;
    }

    vec3 normal = texture(uNormalMap, TexCoord).rgb;
    
    if (uDebugExport == 2) // Normal
    {
        FragColor = vec4(normal, 1.0);
        return;
    }

    float pixelDepth = texture(uDepthMap, TexCoord).r;
    if (uDebugExport == 3) // Depth
    {
        FragColor = vec4(vec3(pixelDepth), 1.0);
        return;
    }

    float sr = texture(uSpecularMap, TexCoord).r;
    if (uDebugExport == 5) { FragColor = vec4(vec3(sr), 1.0); return; }

    vec3 emissive = texture(uEmissiveMap, TexCoord).rgb;
    if (uDebugExport == 6) { FragColor = vec4(emissive, 1.0); return; }

    if (uDebugExport == 4) // ShadowMap
    {
        vec2 currUV = vec2(WorldPos.x / uMapSize.x, 1.0 - (WorldPos.y / uMapSize.y));
        float sZ = texture(uShadowMap, currUV).r;
        FragColor = vec4(sZ, 0.0, 0.0, 1.0);
        return;
    }

    float pixelHeight = pixelDepth * 255.0; // Local height 0-255
    float worldPixelZ = uBaseZ + pixelHeight; // Total world Z
    
    normal.y = 1.0 - normal.y; // Flip Y to match screen-space (Y-down)
    normal = normalize(normal * 2.0 - 1.0);
    
    vec2 dirToPixel = WorldPos - uLightPos;
    float dist = length(dirToPixel);
    float dRatio = clamp(dist / uLightRange, 0.0, 1.0);
    float attenuation = 1.0 - (dRatio * dRatio); // Quadratic falloff for wider coverage
    
    // 3D Lighting with normal and depth mapping
    vec3 lightPos3D = vec3(uLightPos, uLightZ); 
    vec3 pixelPos3D = vec3(WorldPos, worldPixelZ);
    vec3 L = normalize(lightPos3D - pixelPos3D);
    
    // Dot product for diffuse lighting
    float nDotL = max(dot(normal, L), 0.0);
    
    // Combine 2D falloff with normal-based lighting
    attenuation *= nDotL;

    if (uLightType == 1) // Spot
    {
        float radDir = radians(uLightDirection);
        vec2 spotDir = vec2(cos(radDir), sin(radDir));
        float cosTheta = dot(normalize(dirToPixel), spotDir);
        float cosCutoff = cos(radians(uSpotAngle * 0.5));
        float cosOuterCutoff = cos(radians(uSpotAngle * 0.5 + 5.0)); // 5 degree soft edge
        
        float epsilon = cosCutoff - cosOuterCutoff;
        float spotIntensity = clamp((cosTheta - cosOuterCutoff) / epsilon, 0.0, 1.0);
        attenuation *= spotIntensity;
    }

    // Dynamic Light FX
    if (uFlickerEnabled != 0)
    {
        float flicker = sin(uTime * 50.0) * sin(uTime * 22.0) * sin(uTime * 11.0);
        attenuation *= 1.0 - (abs(flicker) * uFlickerIntensity);
    }
    if (uPulseEnabled != 0)
    {
        float pulse = sin(uTime * 2.0);
        attenuation *= 1.0 + (pulse * uPulseIntensity);
    }

    if (uCookieEnabled != 0)
    {
        vec2 cookieUV = (WorldPos - uLightPos) / (uLightRange * 2.0) + 0.5;
        float cookie = texture(uCookieMap, cookieUV).r;
        attenuation *= cookie;
    }

    attenuation *= uLightIntensity;
    
    float shadowFactor = 1.0;
    
    if (uShadowEnabled != 0 && uReceiveShadows != 0)
    {
        vec2 currUV = vec2(WorldPos.x / uMapSize.x, 1.0 - (WorldPos.y / uMapSize.y));
        vec2 lightUV = vec2(uLightPos.x / uMapSize.x, 1.0 - (uLightPos.y / uMapSize.y));
        
        vec2 rayDir = lightUV - currUV;
        float distToLightWorld = length(uLightPos - WorldPos);
        
        float totalHit = 0.0;
        const int NUM_SAMPLES = 4;
        const int STEPS_PER_SAMPLE = 64; 
        
        for (int s = 0; s < NUM_SAMPLES; s++)
        {
            float sampleHit = 1.0;
            // Distinct jitter per sample for multi-sample averaging
            vec2 jitter = hash2(WorldPos + float(s) * 0.618) * uShadowSoftness * (1.0 / 1024.0);

            for (int i = 1; i < STEPS_PER_SAMPLE; i++)
            {
                float t = float(i) / float(STEPS_PER_SAMPLE);
                vec2 sampleUV = currUV + (rayDir + jitter) * t;
                
                // Sample scene height (0-1 range)
                float sampledZ = texture(uShadowMap, sampleUV).r * 512.0;
                
                // Ray height interpolates linearly from pixel to light source
                float rayZ = mix(worldPixelZ, uLightZ, t);
                
                // If geometry is higher than the ray at this point, we are in shadow
                if (sampledZ > rayZ + 0.5) 
                {
                    if (uInfiniteShadows != 0)
                    {
                        sampleHit = 0.0;
                    }
                    else
                    {
                        // Linear falloff for short shadows based on world distance
                        float occDistWorld = t * distToLightWorld;
                        sampleHit = clamp(occDistWorld / uShadowLength, 0.0, 1.0);
                    }
                    break;
                }
            }
            totalHit += sampleHit;
        }
        shadowFactor = totalHit / float(NUM_SAMPLES);
    }

    // Specular Highlight
    vec3 V = vec3(0.0, 0.0, 1.0); 
    vec3 H = normalize(L + V);
    float spec = pow(max(dot(normal, H), 0.0), 32.0) * sr;
    vec3 specularColor = uLightColor * spec;

    // Final color for this pass
    vec3 ambient = uAmbientColor * 0.2; 
    vec3 combinedLighting = (texColor.rgb * attenuation * shadowFactor) + (specularColor * attenuation * shadowFactor);
    
    FragColor = vec4(combinedLighting + (emissive * 5.0) + (texColor.rgb * ambient), texColor.a);
}
