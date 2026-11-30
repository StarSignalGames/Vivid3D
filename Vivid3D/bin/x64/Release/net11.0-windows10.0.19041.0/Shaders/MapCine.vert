#version 330 core
layout (location = 0) in vec3 aPosition;
layout (location = 1) in vec2 aTexCoord;
layout (location = 2) in vec4 aColor;

out vec2 TexCoord;
out vec4 Color;
out vec2 WorldPos;

uniform mat4 projection;
uniform vec2 uCameraPos;
uniform float uCameraScale;
uniform float uCameraRotation;
uniform vec2 uViewportCenter;

vec2 rotate(vec2 v, float a) {
    float s = sin(a);
    float c = cos(a);
    return vec2(v.x * c - v.y * s, v.x * s + v.y * c);
}

void main()
{
    TexCoord = aTexCoord;
    Color = aColor;
    
    // Reverse screen to world logic:
    // ScreenPos = ViewCenter + Rotate( (WorldPos - CameraPos) * Scale, Rotation )
    // So: WorldPos = Rotate( (ScreenPos - ViewCenter), -Rotation ) / Scale + CameraPos
    
    vec2 p_rel = rotate(aPosition.xy - uViewportCenter, -uCameraRotation);
    WorldPos = (p_rel / uCameraScale) + uCameraPos;

    gl_Position = projection * vec4(aPosition, 1.0);
}
