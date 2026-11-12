#version 330 core
in vec2 vTexCoord;
out vec4 FragColor;

uniform sampler2D texture0;
uniform int uSamples;
uniform float uSpacing;
uniform vec3 uIrisColor;

uniform int uIrisType; // 0 = Radial, 1 = Cinema
uniform vec2 uCenter;
uniform float uAspect;
uniform float uFanSpread;

void main() {
    vec3 result = vec3(0.0);
    
    if (uIrisType == 0) { // Radial Starburst
        for (int j = 0; j < 3; j++) {
            float angle = radians(float(j) * 60.0 + 30.0);
            vec2 dir = vec2(cos(angle), sin(angle)) * uSpacing;
            
            for (int i = -uSamples; i <= uSamples; i++) {
                float weight = 1.0 - (abs(float(i)) / float(uSamples));
                weight = pow(weight, 3.0);
                
                vec2 suv = vTexCoord + dir * float(i);
                if (suv.x >= 0.0 && suv.x <= 1.0 && suv.y >= 0.0 && suv.y <= 1.0) {
                    result += texture(texture0, suv).rgb * weight;
                }
            }
        }
    } else { // Cinema (Directional Fan)
        vec2 dirToCenter = vTexCoord - uCenter;
        // Adjust for aspect ratio for correct angular direction
        dirToCenter.x *= uAspect;
        vec2 primaryDir = normalize(dirToCenter);
        
        // Sample towards the center to find light sources that "emit" streaks outwards
        vec2 sampleDir = -primaryDir * uSpacing;
        
        // Multi-directional fan (sample 7 angles around the primary direction)
        for (int j = 0; j < 7; j++) {
            float angleOffset = (float(j) - 3.0) * uFanSpread;
            float c = cos(angleOffset);
            float s = sin(angleOffset);
            vec2 angledDir = vec2(
                sampleDir.x * c - sampleDir.y * s,
                sampleDir.x * s + sampleDir.y * c
            );
            
            // Note: In cinema mode, we only sample "backwards" towards the source
            for (int i = 1; i <= uSamples; i++) {
                float weight = 1.0 - (float(i) / float(uSamples));
                weight = pow(weight, 4.0); // Sharper streaks
                
                vec2 suv = vTexCoord + angledDir * float(i);
                if (suv.x >= 0.0 && suv.x <= 1.0 && suv.y >= 0.0 && suv.y <= 1.0) {
                    result += texture(texture0, suv).rgb * weight * 0.15; // Lower weighting per sample
                }
            }
        }
    }
    
    FragColor = vec4(result * uIrisColor, 1.0);
}
