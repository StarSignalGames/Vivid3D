#version 450
layout(location = 0) in vec2 vPageUv;
void main() {
    if (vPageUv.x < 0.0 || vPageUv.y < 0.0 || vPageUv.x > 1.0 || vPageUv.y > 1.0)
        discard;
}
