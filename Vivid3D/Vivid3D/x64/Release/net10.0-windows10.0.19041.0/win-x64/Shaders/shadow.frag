#version 330 core

in vec4 vWorldPos;

uniform vec3 uLightPos;
uniform float uLightRange;

out float FragColor;

void main()
{
    // Distance between light and fragment
    float distance = length(vWorldPos.xyz - uLightPos);
    
    // Store as normalized distance [0, 1] relative to light range
    // R32f format
    FragColor = distance / uLightRange;
}
