#version 330 core
out vec4 FragColor;
// No in vec2 vTexCoord! We use gl_FragCoord for pixel-perfect alignment.
uniform sampler2D uColorMap;

void main() {
    // texelFetch ensures we copy exactly the same pixel data with ZERO spatial shift
    FragColor = texelFetch(uColorMap, ivec2(gl_FragCoord.xy), 0);
}
