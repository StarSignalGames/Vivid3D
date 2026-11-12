#version 330 core
in vec2 vTexCoord;
in vec4 vColor;
out vec4 FragColor;
uniform sampler2D texture0;
uniform float uExposure;    // Overall brightness scale (default 1.0)
uniform float uContrast;    // Mid-tone contrast lift (default 1.0)
uniform float uSaturation;  // Colour saturation (default 1.0)

// Narkowicz 2015 ACES fit
vec3 ACESFilm(vec3 x)
{
    float a = 2.51;
    float b = 0.03;
    float c = 2.43;
    float d = 0.59;
    float e = 0.14;
    return clamp((x * (a * x + b)) / (x * (c * x + d) + e), 0.0, 1.0);
}

vec3 adjustSaturation(vec3 col, float sat)
{
    float grey = dot(col, vec3(0.2126, 0.7152, 0.0722));
    return mix(vec3(grey), col, sat);
}

void main()
{
    vec3 col = texture(texture0, vTexCoord).rgb;

    // Exposure adjustment
    col *= uExposure;

    // Mild contrast in log space
    col = pow(max(col, 0.0), vec3(1.0 / max(uContrast, 0.01)));

    // ACES tone mapping
    col = ACESFilm(col);

    // Saturation
    col = adjustSaturation(col, uSaturation);

    // Gamma correction (sRGB)
    col = pow(col, vec3(1.0 / 2.2));

    FragColor = vec4(col, 1.0);
}
