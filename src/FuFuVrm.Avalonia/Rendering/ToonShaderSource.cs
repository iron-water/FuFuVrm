namespace FuFuVrm.Avalonia;

/// <summary>
/// Dual-dialect GLSL shader generator emitting valid OpenGL ES 3.0 (#version 300 es, ANGLE)
/// and Desktop OpenGL 3.3 (#version 330 core) programs for GPU-skinned NPR Pop-Art / Cel-Toon
/// rendering and inverted-hull comic ink outlines.
/// </summary>
public static class ToonShaderSource
{
    public const int MaxGpuBones = 128;

    private static string Header(bool isOpenGlEs) => isOpenGlEs
        ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
        : "#version 330 core\n";

    public static string BuildToonVertex(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aTexCoord;
        layout(location = 3) in vec4 aJoints;
        layout(location = 4) in vec4 aWeights;

        uniform mat4 uViewProj;
        uniform mat4 uModel;
        uniform int uUseSkinning;
        uniform mat4 uBones[{{MaxGpuBones}}];

        out vec3 vWorldPos;
        out vec3 vWorldNormal;
        out vec2 vTexCoord;

        void main() {
            vec4 localPos = vec4(aPosition, 1.0);
            vec3 localNorm = aNormal;
            if (uUseSkinning != 0) {
                int j0 = clamp(int(aJoints.x + 0.5), 0, {{MaxGpuBones - 1}});
                int j1 = clamp(int(aJoints.y + 0.5), 0, {{MaxGpuBones - 1}});
                int j2 = clamp(int(aJoints.z + 0.5), 0, {{MaxGpuBones - 1}});
                int j3 = clamp(int(aJoints.w + 0.5), 0, {{MaxGpuBones - 1}});
                mat4 skin = uBones[j0] * aWeights.x
                          + uBones[j1] * aWeights.y
                          + uBones[j2] * aWeights.z
                          + uBones[j3] * aWeights.w;
                vec4 worldPos = skin * localPos;
                vWorldPos = worldPos.xyz;
                vWorldNormal = normalize(mat3(skin) * localNorm);
                gl_Position = uViewProj * worldPos;
            } else {
                vec4 worldPos = uModel * localPos;
                vWorldPos = worldPos.xyz;
                vWorldNormal = normalize(mat3(uModel) * localNorm);
                gl_Position = uViewProj * worldPos;
            }
            vTexCoord = aTexCoord;
        }
        """;

    public static string BuildToonFragment(bool isOpenGlEs) => Header(isOpenGlEs) + """
        in vec3 vWorldPos;
        in vec3 vWorldNormal;
        in vec2 vTexCoord;

        uniform sampler2D uBaseTex;
        uniform vec4 uBaseColor;
        uniform vec3 uShadeColor;
        uniform vec3 uEmissiveColor;
        uniform int uAlphaMode;
        uniform float uAlphaCutoff;
        uniform int uIsUnlit;

        uniform vec3 uCameraPos;
        uniform vec3 uLightDir;
        uniform float uShadowThreshold;
        uniform float uShadowSmoothness;
        uniform float uShadowTintStrength;
        uniform vec3 uRimColor;
        uniform float uRimIntensity;
        uniform float uRimPower;
        uniform vec3 uSecondaryRimColor;
        uniform float uSecondaryRimIntensity;
        uniform float uHalftoneStrength;
        uniform float uHalftoneScale;
        uniform float uScanlineStrength;
        uniform float uSaturationBoost;
        uniform float uTime;

        out vec4 fragColor;

        float popHalftone(vec2 fragCoord, float scale) {
            float angle = 0.785398; // 45 deg manga screentone angle
            float c = cos(angle);
            float s = sin(angle);
            vec2 rot = vec2(fragCoord.x * c - fragCoord.y * s, fragCoord.x * s + fragCoord.y * c);
            vec2 cell = fract(rot / max(scale, 2.0)) - 0.5;
            float dist = length(cell);
            return 1.0 - smoothstep(0.22, 0.34, dist);
        }

        void main() {
            vec4 tex = texture(uBaseTex, vTexCoord);
            vec4 albedo = tex * uBaseColor;
            float alpha = albedo.a;

            if (uAlphaMode == 1 && alpha < uAlphaCutoff) {
                discard;
            }
            if (uAlphaMode == 0) {
                alpha = 1.0;
            }

            vec3 n = normalize(vWorldNormal);
            if (!gl_FrontFacing) {
                n = -n;
            }
            vec3 v = normalize(uCameraPos - vWorldPos);
            vec3 l = normalize(uLightDir);

            vec3 litColor;
            if (uIsUnlit != 0) {
                litColor = albedo.rgb;
            } else {
                float ndotl = dot(n, l);
                float celBand = smoothstep(
                    uShadowThreshold - uShadowSmoothness,
                    uShadowThreshold + uShadowSmoothness,
                    ndotl);

                // Pop-art cel shade mix.
                vec3 shadedBase = albedo.rgb * mix(vec3(1.0), uShadeColor, uShadowTintStrength);

                // Rotated manga halftone dots concentrated near the cel shadow transition.
                if (uHalftoneStrength > 0.001) {
                    float shadowMask = 1.0 - celBand;
                    float dotVal = popHalftone(gl_FragCoord.xy, uHalftoneScale);
                    shadedBase = mix(shadedBase, shadedBase * 0.72, dotVal * shadowMask * uHalftoneStrength);
                }

                // Crisp anime specular highlight pop on key-lit crest.
                vec3 h = normalize(l + v);
                float spec = smoothstep(0.92, 0.96, max(dot(n, h), 0.0)) * celBand;

                litColor = mix(shadedBase, albedo.rgb, celBand) + vec3(0.18) * spec;

                // Dual Fresnel rim light: primary teal key-side rim + secondary magenta edge pop.
                float fresnel = pow(clamp(1.0 - max(dot(n, v), 0.0), 0.0, 1.0), max(uRimPower, 0.5));
                float keySide = smoothstep(-0.2, 0.65, ndotl);
                float backSide = 1.0 - keySide;
                litColor += uRimColor * fresnel * uRimIntensity * (0.45 + 0.55 * keySide);
                litColor += uSecondaryRimColor * fresnel * uSecondaryRimIntensity * backSide;
            }

            litColor += uEmissiveColor;

            // Optional cyber scanline micro-texture.
            if (uScanlineStrength > 0.001) {
                float scan = 0.5 + 0.5 * sin(gl_FragCoord.y * 1.45 - uTime * 3.0);
                litColor *= mix(1.0, 0.88 + 0.12 * scan, uScanlineStrength);
            }

            // Gentle pop-art vibrancy boost.
            float luma = dot(litColor, vec3(0.299, 0.587, 0.114));
            litColor = clamp(mix(vec3(luma), litColor, uSaturationBoost), 0.0, 1.0);

            // Output premultiplied alpha for clean Avalonia transparent surface compositing.
            fragColor = vec4(litColor * alpha, alpha);
        }
        """;

    public static string BuildOutlineVertex(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aTexCoord;
        layout(location = 3) in vec4 aJoints;
        layout(location = 4) in vec4 aWeights;

        uniform mat4 uViewProj;
        uniform mat4 uModel;
        uniform int uUseSkinning;
        uniform mat4 uBones[{{MaxGpuBones}}];
        uniform float uOutlineWidth;

        out vec2 vTexCoord;

        void main() {
            vec4 localPos = vec4(aPosition, 1.0);
            vec3 worldPos;
            vec3 worldNorm;
            if (uUseSkinning != 0) {
                int j0 = clamp(int(aJoints.x + 0.5), 0, {{MaxGpuBones - 1}});
                int j1 = clamp(int(aJoints.y + 0.5), 0, {{MaxGpuBones - 1}});
                int j2 = clamp(int(aJoints.z + 0.5), 0, {{MaxGpuBones - 1}});
                int j3 = clamp(int(aJoints.w + 0.5), 0, {{MaxGpuBones - 1}});
                mat4 skin = uBones[j0] * aWeights.x
                          + uBones[j1] * aWeights.y
                          + uBones[j2] * aWeights.z
                          + uBones[j3] * aWeights.w;
                worldPos = (skin * localPos).xyz;
                worldNorm = normalize(mat3(skin) * aNormal);
            } else {
                worldPos = (uModel * localPos).xyz;
                worldNorm = normalize(mat3(uModel) * aNormal);
            }

            worldPos += worldNorm * uOutlineWidth;
            gl_Position = uViewProj * vec4(worldPos, 1.0);
            vTexCoord = aTexCoord;
        }
        """;

    public static string BuildOutlineFragment(bool isOpenGlEs) => Header(isOpenGlEs) + """
        in vec2 vTexCoord;

        uniform sampler2D uBaseTex;
        uniform vec3 uOutlineColor;
        uniform int uAlphaMode;
        uniform float uAlphaCutoff;

        out vec4 fragColor;

        void main() {
            if (uAlphaMode == 1) {
                float a = texture(uBaseTex, vTexCoord).a;
                if (a < uAlphaCutoff) {
                    discard;
                }
            }
            fragColor = vec4(uOutlineColor, 1.0);
        }
        """;
}
