#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D texture0; // The Bokeh output
uniform vec2 uTexelSize;

void main() {
    vec4 accumulation = vec4(0.0);
    float totalWeight = 0.0;
    
    // 5x5 Smoothing Filter to glue the jittered bokeh samples together
    // This removes the "dotted" starfield look and turns it into a solid mass.
    float weights[3] = float[](0.4, 0.3, 0.1); // Center, mid, edge weights
    
    for (int y = -2; y <= 2; y++) {
        for (int x = -2; x <= 2; x++) {
            float weight = weights[abs(x)] * weights[abs(y)];
            accumulation += texture(texture0, vTexCoord + vec2(x, y) * uTexelSize) * weight;
            totalWeight += weight;
        }
    }
    
    FragColor = accumulation / totalWeight;
}
