#version 330 core
out vec2 FragColor; // 2-channel dilation
in vec2 vTexCoord;

uniform sampler2D texture0;
uniform vec2 uTexelSize;

void main() {
    vec2 maxCoc = vec2(0.0);
    
    // 5x5 Max filter to dilate both Far and Near CoC fields.
    // Wider dilation ensures smoother "Near-Field Bleeding" 
    // and eliminates flickering at the edges of blurry objects.
    for (int y = -2; y <= 2; y++) {
        for (int x = -2; x <= 2; x++) {
            vec2 c = texture(texture0, vTexCoord + vec2(x, y) * uTexelSize).rg;
            maxCoc = max(maxCoc, c);
        }
    }
    
    FragColor = maxCoc;
}
