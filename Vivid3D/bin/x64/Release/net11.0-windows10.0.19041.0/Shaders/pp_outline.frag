#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;

uniform sampler2D texture0; // Original Scene
uniform sampler2D texture1; // Sprite Mask
uniform vec4 uOutlineColor;
uniform float uWidth;

void main() {
    vec2 uv = vTexCoord;
    vec2 res = textureSize(texture1, 0);
    float mask = texture(texture1, uv).r;
    
    if (mask > 0.5) {
        // Inside sprite, just return original scene
        FragColor = texture(texture0, uv);
        return;
    }
    
    // Multi-tap edge detection on the mask
    bool edge = false;
    for(float x = -uWidth; x <= uWidth; x += 1.0) {
        for(float y = -uWidth; y <= uWidth; y += 1.0) {
            if (x == 0.0 && y == 0.0) continue;
            vec2 offset = vec2(x, y) / res;
            if (texture(texture1, uv + offset).r > 0.5) {
                edge = true;
                break;
            }
        }
        if (edge) break;
    }
    
    if (edge) {
        FragColor = uOutlineColor;
    } else {
        FragColor = texture(texture0, uv);
    }
}
