#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;

uniform sampler2D texture0;

void main() {
    float alpha = texture(texture0, vTexCoord).a;
    if (alpha < 0.01) discard; 
    FragColor = vec4(1.0, 1.0, 1.0, 1.0); 
}
