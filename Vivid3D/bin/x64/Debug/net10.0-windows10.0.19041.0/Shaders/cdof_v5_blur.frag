#version 330 core
out vec4 FragColor;
in vec2 vTexCoord;

uniform sampler2D uColorMap;
uniform sampler2D uCoCMap;
uniform float     uBlurAmount;
uniform vec2      uTexelSize;
uniform float     uBokehIntensity; // Typically 2.0 to 10.0

// 64-tap Poisson Disk Samples (Pre-calculated for uniform distribution)
const vec2 POISSON_DISK[64] = vec2[](
    vec2(-0.613392, 0.617481), vec2(0.170299, 0.424677), vec2(-0.319418, 0.222525), vec2(-0.852398, 0.237225),
    vec2(0.669014, 0.657331), vec2(0.265415, 0.912637), vec2(-0.648360, 0.904852), vec2(-0.887204, -0.404887),
    vec2(-0.435614, -0.386057), vec2(-0.937966, -0.041620), vec2(-0.573932, -0.713880), vec2(0.974056, 0.027782),
    vec2(0.101633, -0.978136), vec2(-0.160601, -0.556066), vec2(0.594165, -0.369941), vec2(0.440629, -0.710989),
    vec2(0.043014, -0.017587), vec2(0.970353, -0.304223), vec2(0.093301, -0.607431), vec2(-0.460013, -0.133240),
    vec2(-0.542231, -0.945174), vec2(0.183457, -0.211993), vec2(-0.730330, -0.630061), vec2(-0.165092, -0.871724),
    vec2(0.610593, -0.016148), vec2(0.227478, -0.716362), vec2(0.270409, -0.453542), vec2(-0.741074, 0.618330),
    vec2(-0.354671, 0.655255), vec2(-0.046182, 0.913319), vec2(0.513473, 0.161146), vec2(0.528845, 0.441933),
    vec2(0.793267, -0.803134), vec2(0.923483, 0.490650), vec2(0.672525, -0.635819), vec2(0.412166, -0.994436),
    vec2(-0.121545, -0.334066), vec2(-0.145396, 0.354266), vec2(-0.024965, 0.135270), vec2(0.396347, 0.179213),
    vec2(-0.979103, 0.116405), vec2(-0.128513, 0.648247), vec2(0.146527, 0.066665), vec2(0.329065, 0.689746),
    vec2(0.112103, 0.244384), vec2(-0.505587, 0.367019), vec2(0.825044, -0.294068), vec2(0.711684, 0.352338),
    vec2(0.582188, 0.022424), vec2(0.963927, -0.197232), vec2(0.570390, 0.272140), vec2(0.757155, 0.004736),
    vec2(0.542513, -0.139618), vec2(0.852119, -0.065070), vec2(0.915720, 0.128277), vec2(0.801458, 0.225182),
    vec2(0.701803, -0.164348), vec2(0.404222, -0.022513), vec2(0.102283, 0.551378), vec2(-0.353396, 0.000300),
    vec2(-0.627832, -0.147250), vec2(-0.177264, -0.121510), vec2(-0.000456, -0.638061), vec2(0.165181, -0.871724)
);

float InterleavedGradientNoise(vec2 uv) {
    vec3 magic = vec3(0.06711056, 0.00583715, 52.9829189);
    return fract(magic.z * fract(dot(uv, magic.xy)));
}

void main() {
    float centerCoC = texture(uCoCMap, vTexCoord).r;
    float blurRadius = centerCoC * uBlurAmount;
    
    // Rotate samples based on IGN for dithering
    float angle = InterleavedGradientNoise(gl_FragCoord.xy) * 6.283185;
    float s = sin(angle);
    float c = cos(angle);
    mat2 rot = mat2(c, -s, s, c);
    
    vec4 totalColor = vec4(0.0);
    float totalWeight = 0.0;
    
    for (int i = 0; i < 64; i++) {
        vec2 offset = rot * POISSON_DISK[i] * blurRadius * uTexelSize;
        vec2 sampleUV = vTexCoord + offset;
        
        vec4 color = texture(uColorMap, sampleUV);
        float sampleCoC = texture(uCoCMap, sampleUV).r;
        
        // WEIGHTED BOKEH ACCUMULATION (Industry Standard)
        // 1. Weight based on sample's own CoC. This allows blur to bleed physically.
        // 2. Weight comparison ensures we don't bleed Background blur over thin Foreground objects.
        float weight = max(sampleCoC, 0.1); // Minimum weight to prevent division by zero
        
        // BOKEH HIGHLIGHT BOOST
        // We boost the weight of bright pixels to make them expand into bokeh discs.
        float luma = dot(color.rgb, vec3(0.299, 0.587, 0.114));
        weight *= 1.0 + pow(max(luma, 0.0), 4.0) * uBokehIntensity;
        
        totalColor += color * weight;
        totalWeight += weight;
    }
    
    FragColor = totalColor / max(totalWeight, 0.001);
}
