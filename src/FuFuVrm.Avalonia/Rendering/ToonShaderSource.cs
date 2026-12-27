namespace FuFuVrm.Avalonia;

/// <summary>
/// Dual-dialect GLSL shader generator emitting valid OpenGL ES 3.0 (#version 300 es, ANGLE)
/// and Desktop OpenGL 3.3 (#version 330 core) programs for GPU-skinned NPR Pop-Art / Cel-Toon
/// rendering, inverted-hull comic ink outlines, and an optional view-enabled ground shadow pass.
/// Uniform names are interpolated from <see cref="MaterialShaderContract"/> so renderer lookups
/// and both dialect bodies stay in lockstep.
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
        uniform vec4 {{MaterialShaderContract.ExpressionST}};
        layout(location = 3) in vec4 aJoints;
        layout(location = 4) in vec4 aWeights;
        layout(location = {{MaterialShaderContract.VertexColorAttributeLocation}}) in vec4 aColor;

        uniform mat4 {{MaterialShaderContract.ViewProj}};
        uniform mat4 {{MaterialShaderContract.Model}};
        uniform int {{MaterialShaderContract.UseSkinning}};
        uniform mat4 {{MaterialShaderContract.Bones}}[{{MaxGpuBones}}];

        out vec3 vWorldPos;
        out vec3 vWorldNormal;
        out vec2 vTexCoord;
        out vec4 vColor;

        void main() {
            vec4 localPos = vec4(aPosition, 1.0);
            vec3 localNorm = aNormal;
            if ({{MaterialShaderContract.UseSkinning}} != 0) {
                int j0 = clamp(int(aJoints.x + 0.5), 0, {{MaxGpuBones - 1}});
                int j1 = clamp(int(aJoints.y + 0.5), 0, {{MaxGpuBones - 1}});
                int j2 = clamp(int(aJoints.z + 0.5), 0, {{MaxGpuBones - 1}});
                int j3 = clamp(int(aJoints.w + 0.5), 0, {{MaxGpuBones - 1}});
                mat4 skin = {{MaterialShaderContract.Bones}}[j0] * aWeights.x
                          + {{MaterialShaderContract.Bones}}[j1] * aWeights.y
                          + {{MaterialShaderContract.Bones}}[j2] * aWeights.z
                          + {{MaterialShaderContract.Bones}}[j3] * aWeights.w;
                vec4 worldPos = skin * localPos;
                vWorldPos = worldPos.xyz;
                vWorldNormal = normalize(mat3(skin) * localNorm);
                gl_Position = {{MaterialShaderContract.ViewProj}} * worldPos;
            } else {
                vec4 worldPos = {{MaterialShaderContract.Model}} * localPos;
                vWorldPos = worldPos.xyz;
                vWorldNormal = normalize(mat3({{MaterialShaderContract.Model}}) * localNorm);
                gl_Position = {{MaterialShaderContract.ViewProj}} * worldPos;
            }
            vTexCoord = aTexCoord * {{MaterialShaderContract.ExpressionST}}.xy + {{MaterialShaderContract.ExpressionST}}.zw;
            vColor = aColor;
        }
        """;

    public static string BuildToonFragment(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        in vec3 vWorldPos;
        in vec3 vWorldNormal;
        in vec2 vTexCoord;
        in vec4 vColor;

        uniform sampler2D {{MaterialShaderContract.BaseTex}};
        uniform sampler2D {{MaterialShaderContract.ShadeTex}};
        uniform int {{MaterialShaderContract.UseShadeTexture}};
        uniform vec4 {{MaterialShaderContract.BaseColor}};
        uniform vec3 {{MaterialShaderContract.ShadeColor}};
        uniform vec3 {{MaterialShaderContract.EmissiveColor}};
        uniform int {{MaterialShaderContract.AlphaMode}};
        uniform float {{MaterialShaderContract.AlphaCutoff}};
        uniform int {{MaterialShaderContract.AlphaToCoverage}};
        uniform int {{MaterialShaderContract.IsUnlit}};

        uniform vec3 {{MaterialShaderContract.CameraPos}};
        uniform vec3 {{MaterialShaderContract.LightDir}};
        uniform float {{MaterialShaderContract.ShadowThreshold}};
        uniform float {{MaterialShaderContract.ShadowSmoothness}};
        uniform float {{MaterialShaderContract.ShadowTintStrength}};
        uniform vec3 {{MaterialShaderContract.RimColor}};
        uniform float {{MaterialShaderContract.RimIntensity}};
        uniform float {{MaterialShaderContract.RimPower}};
        uniform vec3 {{MaterialShaderContract.SecondaryRimColor}};
        uniform float {{MaterialShaderContract.SecondaryRimIntensity}};
        uniform float {{MaterialShaderContract.HalftoneStrength}};
        uniform float {{MaterialShaderContract.HalftoneScale}};
        uniform float {{MaterialShaderContract.ScanlineStrength}};
        uniform float {{MaterialShaderContract.SaturationBoost}};
        uniform float {{MaterialShaderContract.Time}};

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
            vec4 tex = texture({{MaterialShaderContract.BaseTex}}, vTexCoord);
            // glTF/VRM: COLOR_0 (white when absent) multiplies the base color factor and base texture.
            vec4 albedo = tex * {{MaterialShaderContract.BaseColor}} * vColor;
            float alpha = albedo.a;

            if ({{MaterialShaderContract.AlphaMode}} == 1) {
                if ({{MaterialShaderContract.AlphaToCoverage}} != 0) {
                    // Alpha-to-coverage (view opted in with an MSAA target): soften the mask over one
                    // pixel footprint instead of a hard discard, then let sample coverage resolve it.
                    float aaWidth = max(fwidth(alpha), 0.0001);
                    if (alpha < {{MaterialShaderContract.AlphaCutoff}} - aaWidth) {
                        discard;
                    }
                    alpha = clamp((alpha - ({{MaterialShaderContract.AlphaCutoff}} - aaWidth)) / (2.0 * aaWidth), 0.0, 1.0);
                } else {
                    if (alpha < {{MaterialShaderContract.AlphaCutoff}}) {
                        discard;
                    }
                    // MASK is binary coverage: surviving fragments are fully opaque, so they must not
                    // leak partial texture alpha into the premultiplied blend of the opaque bucket.
                    alpha = 1.0;
                }
            } else if ({{MaterialShaderContract.AlphaMode}} == 0) {
                alpha = 1.0;
            } else if (alpha <= 0.0) {
                // A fully transparent texel must not hide later surfaces in a depth-writing blend.
                discard;
            }

            vec3 n = normalize(vWorldNormal);
            if (!gl_FrontFacing) {
                n = -n;
            }
            vec3 v = normalize({{MaterialShaderContract.CameraPos}} - vWorldPos);
            vec3 l = normalize({{MaterialShaderContract.LightDir}});

            vec3 litColor;
            if ({{MaterialShaderContract.IsUnlit}} != 0) {
                litColor = albedo.rgb;
            } else {
                float ndotl = dot(n, l);
                float celBand = smoothstep(
                    {{MaterialShaderContract.ShadowThreshold}} - {{MaterialShaderContract.ShadowSmoothness}},
                    {{MaterialShaderContract.ShadowThreshold}} + {{MaterialShaderContract.ShadowSmoothness}},
                    ndotl);

                // Pop-art cel shade mix. An authored MToon shadeMultiplyTexture (ShadeTextureIndex)
                // replaces the derived albedo*tint shade; without one the legacy derived tint path is
                // kept bit-for-bit so existing procedural materials render unchanged.
                vec3 shadedBase;
                if ({{MaterialShaderContract.UseShadeTexture}} != 0) {
                    vec3 shadeTexel = texture({{MaterialShaderContract.ShadeTex}}, vTexCoord).rgb;
                    shadedBase = shadeTexel * {{MaterialShaderContract.ShadeColor}} * vColor.rgb;
                } else {
                    shadedBase = albedo.rgb * mix(vec3(1.0), {{MaterialShaderContract.ShadeColor}}, {{MaterialShaderContract.ShadowTintStrength}});
                }

                // Rotated manga halftone dots concentrated near the cel shadow transition.
                if ({{MaterialShaderContract.HalftoneStrength}} > 0.001) {
                    float shadowMask = 1.0 - celBand;
                    float dotVal = popHalftone(gl_FragCoord.xy, {{MaterialShaderContract.HalftoneScale}});
                    shadedBase = mix(shadedBase, shadedBase * 0.72, dotVal * shadowMask * {{MaterialShaderContract.HalftoneStrength}});
                }

                // Crisp anime specular highlight pop on key-lit crest.
                vec3 h = normalize(l + v);
                float spec = smoothstep(0.92, 0.96, max(dot(n, h), 0.0)) * celBand;

                litColor = mix(shadedBase, albedo.rgb, celBand) + vec3(0.18) * spec;

                // Dual Fresnel rim light: primary teal key-side rim + secondary magenta edge pop.
                float fresnel = pow(clamp(1.0 - max(dot(n, v), 0.0), 0.0, 1.0), max({{MaterialShaderContract.RimPower}}, 0.5));
                float keySide = smoothstep(-0.2, 0.65, ndotl);
                float backSide = 1.0 - keySide;
                litColor += {{MaterialShaderContract.RimColor}} * fresnel * {{MaterialShaderContract.RimIntensity}} * (0.45 + 0.55 * keySide);
                litColor += {{MaterialShaderContract.SecondaryRimColor}} * fresnel * {{MaterialShaderContract.SecondaryRimIntensity}} * backSide;
            }

            litColor += {{MaterialShaderContract.EmissiveColor}};

            // Optional cyber scanline micro-texture.
            if ({{MaterialShaderContract.ScanlineStrength}} > 0.001) {
                float scan = 0.5 + 0.5 * sin(gl_FragCoord.y * 1.45 - {{MaterialShaderContract.Time}} * 3.0);
                litColor *= mix(1.0, 0.88 + 0.12 * scan, {{MaterialShaderContract.ScanlineStrength}});
            }

            // Gentle pop-art vibrancy boost.
            float luma = dot(litColor, vec3(0.299, 0.587, 0.114));
            litColor = clamp(mix(vec3(luma), litColor, {{MaterialShaderContract.SaturationBoost}}), 0.0, 1.0);

            if ({{MaterialShaderContract.AlphaToCoverage}} != 0) {
                // Alpha-to-coverage samples coverage from alpha; alpha-to-one restores opaque blending.
                fragColor = vec4(litColor, alpha);
            } else {
                // Output premultiplied alpha for clean Avalonia transparent surface compositing.
                fragColor = vec4(litColor * alpha, alpha);
            }
        }
        """;

    public static string BuildOutlineVertex(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aTexCoord;
        uniform vec4 {{MaterialShaderContract.ExpressionST}};
        layout(location = 3) in vec4 aJoints;
        layout(location = 4) in vec4 aWeights;

        uniform mat4 {{MaterialShaderContract.ViewProj}};
        uniform mat4 {{MaterialShaderContract.Model}};
        uniform int {{MaterialShaderContract.UseSkinning}};
        uniform mat4 {{MaterialShaderContract.Bones}}[{{MaxGpuBones}}];
        uniform float {{MaterialShaderContract.OutlineWidth}};

        out vec2 vTexCoord;

        void main() {
            vec4 localPos = vec4(aPosition, 1.0);
            vec3 worldPos;
            vec3 worldNorm;
            if ({{MaterialShaderContract.UseSkinning}} != 0) {
                int j0 = clamp(int(aJoints.x + 0.5), 0, {{MaxGpuBones - 1}});
                int j1 = clamp(int(aJoints.y + 0.5), 0, {{MaxGpuBones - 1}});
                int j2 = clamp(int(aJoints.z + 0.5), 0, {{MaxGpuBones - 1}});
                int j3 = clamp(int(aJoints.w + 0.5), 0, {{MaxGpuBones - 1}});
                mat4 skin = {{MaterialShaderContract.Bones}}[j0] * aWeights.x
                          + {{MaterialShaderContract.Bones}}[j1] * aWeights.y
                          + {{MaterialShaderContract.Bones}}[j2] * aWeights.z
                          + {{MaterialShaderContract.Bones}}[j3] * aWeights.w;
                worldPos = (skin * localPos).xyz;
                worldNorm = normalize(mat3(skin) * aNormal);
            } else {
                worldPos = ({{MaterialShaderContract.Model}} * localPos).xyz;
                worldNorm = normalize(mat3({{MaterialShaderContract.Model}}) * aNormal);
            }

            worldPos += worldNorm * {{MaterialShaderContract.OutlineWidth}};
            gl_Position = {{MaterialShaderContract.ViewProj}} * vec4(worldPos, 1.0);
            vTexCoord = aTexCoord * {{MaterialShaderContract.ExpressionST}}.xy + {{MaterialShaderContract.ExpressionST}}.zw;
        }
        """;

    public static string BuildOutlineFragment(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        in vec2 vTexCoord;

        uniform sampler2D {{MaterialShaderContract.BaseTex}};
        uniform vec3 {{MaterialShaderContract.OutlineColor}};
        uniform int {{MaterialShaderContract.AlphaMode}};
        uniform float {{MaterialShaderContract.AlphaCutoff}};
        uniform int {{MaterialShaderContract.AlphaToCoverage}};

        out vec4 fragColor;

        void main() {
            float alpha = 1.0;
            if ({{MaterialShaderContract.AlphaMode}} == 1) {
                float a = texture({{MaterialShaderContract.BaseTex}}, vTexCoord).a;
                if ({{MaterialShaderContract.AlphaToCoverage}} != 0) {
                    float aaWidth = max(fwidth(a), 0.0001);
                    if (a < {{MaterialShaderContract.AlphaCutoff}} - aaWidth) {
                        discard;
                    }
                    alpha = clamp((a - ({{MaterialShaderContract.AlphaCutoff}} - aaWidth)) / (2.0 * aaWidth), 0.0, 1.0);
                } else if (a < {{MaterialShaderContract.AlphaCutoff}}) {
                    discard;
                }
            }
            fragColor = vec4({{MaterialShaderContract.OutlineColor}}, alpha);
        }
        """;

    /// <summary>
    /// Optional ground contact shadow quad (world-space, generated from <c>gl_VertexID</c> so no VBO
    /// is required). A view opts in through <see cref="ToonShaderStyle.GroundShadowEnabled"/>.
    /// </summary>
    public static string BuildGroundShadowVertex(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        uniform mat4 {{MaterialShaderContract.ViewProj}};
        uniform vec3 {{MaterialShaderContract.GroundCenter}};
        uniform vec2 {{MaterialShaderContract.GroundHalfExtent}};

        out vec2 vUv;

        void main() {
            float u = float(gl_VertexID & 1);
            float v = float((gl_VertexID >> 1) & 1);
            vec3 worldPos = vec3(
                {{MaterialShaderContract.GroundCenter}}.x + (u * 2.0 - 1.0) * {{MaterialShaderContract.GroundHalfExtent}}.x,
                {{MaterialShaderContract.GroundCenter}}.y,
                {{MaterialShaderContract.GroundCenter}}.z + (v * 2.0 - 1.0) * {{MaterialShaderContract.GroundHalfExtent}}.y);
            vUv = vec2(u, v);
            gl_Position = {{MaterialShaderContract.ViewProj}} * vec4(worldPos, 1.0);
        }
        """;

    public static string BuildGroundShadowFragment(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        in vec2 vUv;

        uniform vec3 {{MaterialShaderContract.ShadowColor}};
        uniform float {{MaterialShaderContract.ShadowOpacity}};

        out vec4 fragColor;

        void main() {
            vec2 p = vUv * 2.0 - 1.0;
            float falloff = 1.0 - smoothstep(0.25, 1.0, length(p));
            float alpha = clamp(falloff * {{MaterialShaderContract.ShadowOpacity}}, 0.0, 1.0);
            fragColor = vec4({{MaterialShaderContract.ShadowColor}} * alpha, alpha);
        }
        """;
}
