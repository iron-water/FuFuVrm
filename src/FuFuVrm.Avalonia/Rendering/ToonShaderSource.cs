namespace FuFuVrm.Avalonia;

/// <summary>
/// Dual-dialect GLSL shader generator emitting valid OpenGL ES 3.0 (#version 300 es, ANGLE)
/// and Desktop OpenGL 3.3 (#version 330 core) programs for both faithful VRM MToon 1.0 rendering
/// (shadingShift/toony, GI equalization, matcap, derivative normal maps, emissiveStrength, rim
/// lift/lightingMix, world/screen outlines, sRGB encoding) and optional stylized NPR presets.
/// Uniform names are interpolated from <see cref="MaterialShaderContract"/> so renderer lookups
/// and both dialect bodies stay in lockstep.
/// </summary>
public static class ToonShaderSource
{
    /// <summary>
    /// 52 matrices = 208 vec4 uniforms, keeping total vertex uniform vectors safely below the
    /// OpenGL ES 3.0 / Desktop OpenGL 3.3 guaranteed minimum of 256 vec4. Larger skins fall back
    /// seamlessly to CPU skinning.
    /// </summary>
    public const int MaxGpuBones = 52;

    private static string Header(bool isOpenGlEs) => isOpenGlEs
        ? "#version 300 es\nprecision highp float;\nprecision highp int;\n"
        : "#version 330 core\n";

    public static string BuildToonVertex(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        layout(location = 0) in vec3 aPosition;
        layout(location = 1) in vec3 aNormal;
        layout(location = 2) in vec2 aTexCoord;
        layout(location = 3) in vec4 aJoints;
        layout(location = 4) in vec4 aWeights;
        layout(location = {{MaterialShaderContract.VertexColorAttributeLocation}}) in vec4 aColor;

        uniform mat4 {{MaterialShaderContract.ViewProj}};
        uniform mat4 {{MaterialShaderContract.Model}};
        uniform vec4 {{MaterialShaderContract.ExpressionST}};
        uniform int {{MaterialShaderContract.UseSkinning}};
        uniform mat4 {{MaterialShaderContract.Bones}}[{{MaxGpuBones}}];

        out vec3 vWorldPos;
        out vec3 vWorldNormal;
        out vec2 vTexCoord;
        out vec4 vColor;

        vec3 safeNorm(vec3 v) {
            float l2 = dot(v, v);
            return l2 > 1e-12 ? v * inversesqrt(l2) : vec3(0.0, 1.0, 0.0);
        }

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
                vWorldNormal = safeNorm(mat3(skin) * localNorm);
                gl_Position = {{MaterialShaderContract.ViewProj}} * worldPos;
            } else {
                vec4 worldPos = {{MaterialShaderContract.Model}} * localPos;
                vWorldPos = worldPos.xyz;
                vWorldNormal = safeNorm(mat3({{MaterialShaderContract.Model}}) * localNorm);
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
        uniform sampler2D {{MaterialShaderContract.MatcapTex}};
        uniform sampler2D {{MaterialShaderContract.NormalTex}};
        uniform sampler2D {{MaterialShaderContract.EmissiveTex}};
        uniform int {{MaterialShaderContract.UseShadeTexture}};
        uniform int {{MaterialShaderContract.UseMatcap}};
        uniform int {{MaterialShaderContract.UseNormalMap}};
        uniform int {{MaterialShaderContract.UseEmissiveTexture}};
        uniform float {{MaterialShaderContract.NormalScale}};
        uniform vec3 {{MaterialShaderContract.MatcapFactor}};
        uniform float {{MaterialShaderContract.EmissiveStrength}};

        uniform vec4 {{MaterialShaderContract.BaseColor}};
        uniform vec3 {{MaterialShaderContract.ShadeColor}};
        uniform vec3 {{MaterialShaderContract.EmissiveColor}};
        uniform int {{MaterialShaderContract.AlphaMode}};
        uniform float {{MaterialShaderContract.AlphaCutoff}};
        uniform int {{MaterialShaderContract.AlphaToCoverage}};
        uniform int {{MaterialShaderContract.IsUnlit}};
        uniform int {{MaterialShaderContract.IsMToon}};

        uniform vec3 {{MaterialShaderContract.CameraPos}};
        uniform vec3 {{MaterialShaderContract.LightDir}};
        uniform vec3 {{MaterialShaderContract.LightColor}};
        uniform vec3 {{MaterialShaderContract.AmbientColor}};
        uniform float {{MaterialShaderContract.SpecularIntensity}};
        uniform float {{MaterialShaderContract.ShadowThreshold}};
        uniform float {{MaterialShaderContract.ShadowSmoothness}};
        uniform float {{MaterialShaderContract.ShadowTintStrength}};
        uniform float {{MaterialShaderContract.ShadingShift}};
        uniform float {{MaterialShaderContract.ShadingToony}};
        uniform float {{MaterialShaderContract.GiEqualization}};
        uniform vec3 {{MaterialShaderContract.RimColor}};
        uniform float {{MaterialShaderContract.RimIntensity}};
        uniform float {{MaterialShaderContract.RimPower}};
        uniform float {{MaterialShaderContract.RimLift}};
        uniform float {{MaterialShaderContract.RimLightingMix}};
        uniform vec3 {{MaterialShaderContract.SecondaryRimColor}};
        uniform float {{MaterialShaderContract.SecondaryRimIntensity}};
        uniform float {{MaterialShaderContract.HalftoneStrength}};
        uniform float {{MaterialShaderContract.HalftoneScale}};
        uniform float {{MaterialShaderContract.ScanlineStrength}};
        uniform float {{MaterialShaderContract.SaturationBoost}};
        uniform int {{MaterialShaderContract.SrgbOutput}};
        uniform float {{MaterialShaderContract.Time}};

        out vec4 fragColor;

        vec3 safeNorm(vec3 v) {
            float l2 = dot(v, v);
            return l2 > 1e-12 ? v * inversesqrt(l2) : vec3(0.0, 1.0, 0.0);
        }

        vec3 linearToSrgb(vec3 c) {
            vec3 x = max(c, vec3(0.0));
            return mix(x * 12.92, 1.055 * pow(x, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), x));
        }

        vec3 perturbNormal(vec3 n, vec3 pos, vec2 uv, vec3 mapN, float scale) {
            vec3 dp1 = dFdx(pos);
            vec3 dp2 = dFdy(pos);
            vec2 duv1 = dFdx(uv);
            vec2 duv2 = dFdy(uv);
            vec3 dp2perp = cross(dp2, n);
            vec3 dp1perp = cross(n, dp1);
            vec3 t = dp2perp * duv1.x + dp1perp * duv2.x;
            vec3 b = dp2perp * duv1.y + dp1perp * duv2.y;
            float maxLen = max(dot(t, t), dot(b, b));
            if (maxLen < 1e-12) return n;
            float invmax = inversesqrt(maxLen);
            mat3 tbn = mat3(t * invmax, b * invmax, n);
            vec3 tangentN = vec3(mapN.xy * scale, mapN.z);
            return safeNorm(tbn * tangentN);
        }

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

            vec3 n = safeNorm(vWorldNormal);
            if (!gl_FrontFacing) {
                n = -n;
            }
            if ({{MaterialShaderContract.UseNormalMap}} != 0) {
                vec3 mapN = texture({{MaterialShaderContract.NormalTex}}, vTexCoord).xyz * 2.0 - 1.0;
                n = perturbNormal(n, vWorldPos, vTexCoord, mapN, {{MaterialShaderContract.NormalScale}});
            }
            vec3 v = safeNorm({{MaterialShaderContract.CameraPos}} - vWorldPos);
            vec3 l = safeNorm({{MaterialShaderContract.LightDir}});

            vec3 emissive = {{MaterialShaderContract.EmissiveColor}} * {{MaterialShaderContract.EmissiveStrength}};
            if ({{MaterialShaderContract.UseEmissiveTexture}} != 0) {
                emissive *= texture({{MaterialShaderContract.EmissiveTex}}, vTexCoord).rgb;
            }

            vec3 litColor;
            if ({{MaterialShaderContract.IsUnlit}} != 0) {
                litColor = albedo.rgb;
            } else if ({{MaterialShaderContract.IsMToon}} != 0) {
                float ndotl = dot(n, l);
                float shift = clamp({{MaterialShaderContract.ShadingShift}}, -1.0, 1.0);
                float toony = clamp({{MaterialShaderContract.ShadingToony}}, 0.0, 1.0);
                float edge = mix(1.0, 0.0, toony);
                float shading = smoothstep(-edge, edge, ndotl + shift);

                vec3 shadedBase;
                if ({{MaterialShaderContract.UseShadeTexture}} != 0) {
                    vec3 shadeTexel = texture({{MaterialShaderContract.ShadeTex}}, vTexCoord).rgb;
                    shadedBase = shadeTexel * {{MaterialShaderContract.ShadeColor}} * vColor.rgb;
                } else {
                    shadedBase = albedo.rgb * {{MaterialShaderContract.ShadeColor}};
                }

                // Direct light + equalized ambient GI approximation per MToon 1.0 giEqualizationFactor.
                vec3 directColor = mix(shadedBase, albedo.rgb, shading) * {{MaterialShaderContract.LightColor}};
                vec3 rawGi = {{MaterialShaderContract.AmbientColor}} * (0.5 + 0.5 * n.y);
                vec3 gi = mix(rawGi, {{MaterialShaderContract.AmbientColor}}, clamp({{MaterialShaderContract.GiEqualization}}, 0.0, 1.0));
                litColor = directColor + shadedBase * gi;

                // Additive view-space MatCap sphere highlight.
                if ({{MaterialShaderContract.UseMatcap}} != 0) {
                    vec3 rightAxis = safeNorm(cross(vec3(0.0, 1.0, 0.0), v));
                    vec3 upAxis = cross(v, rightAxis);
                    vec2 matcapUv = vec2(dot(rightAxis, n), dot(upAxis, n)) * 0.5 + 0.5;
                    litColor += texture({{MaterialShaderContract.MatcapTex}}, matcapUv).rgb * {{MaterialShaderContract.MatcapFactor}};
                }

                // Parametric Fresnel rim with lift and lighting mix.
                float rimBase = clamp(1.0 - max(dot(n, v), 0.0) + {{MaterialShaderContract.RimLift}}, 0.0, 1.0);
                float rimVal = pow(max(rimBase, 0.0), max({{MaterialShaderContract.RimPower}}, 0.001));
                vec3 rimLightFactor = mix(vec3(1.0), {{MaterialShaderContract.LightColor}} * max(0.0, shading), {{MaterialShaderContract.RimLightingMix}});
                litColor += {{MaterialShaderContract.RimColor}} * rimVal * {{MaterialShaderContract.RimIntensity}} * rimLightFactor;
                litColor += emissive;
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
                vec3 h = safeNorm(l + v);
                float spec = smoothstep(0.92, 0.96, max(dot(n, h), 0.0)) * celBand;

                litColor = mix(shadedBase, albedo.rgb, celBand) + vec3({{MaterialShaderContract.SpecularIntensity}}) * spec;

                // Dual Fresnel rim light: primary teal key-side rim + secondary magenta edge pop.
                float rimBase = clamp(1.0 - max(dot(n, v), 0.0), 0.0, 1.0);
                float fresnel = pow(max(rimBase, 0.0), max({{MaterialShaderContract.RimPower}}, 0.5));
                float keySide = smoothstep(-0.2, 0.65, ndotl);
                float backSide = 1.0 - keySide;
                litColor += {{MaterialShaderContract.RimColor}} * fresnel * {{MaterialShaderContract.RimIntensity}} * (0.45 + 0.55 * keySide);
                litColor += {{MaterialShaderContract.SecondaryRimColor}} * fresnel * {{MaterialShaderContract.SecondaryRimIntensity}} * backSide;
                litColor += emissive;
            }

            // Optional cyber scanline micro-texture (only when not faithful unlit/MToon).
            if ({{MaterialShaderContract.ScanlineStrength}} > 0.001 && {{MaterialShaderContract.IsMToon}} == 0) {
                float scan = 0.5 + 0.5 * sin(gl_FragCoord.y * 1.45 - {{MaterialShaderContract.Time}} * 3.0);
                litColor *= mix(1.0, 0.88 + 0.12 * scan, {{MaterialShaderContract.ScanlineStrength}});
            }

            // Gentle pop-art vibrancy boost (1.0 = identity for faithful MToon).
            if (abs({{MaterialShaderContract.SaturationBoost}} - 1.0) > 0.001) {
                float luma = dot(litColor, vec3(0.299, 0.587, 0.114));
                litColor = mix(vec3(luma), litColor, {{MaterialShaderContract.SaturationBoost}});
            }

            litColor = clamp(litColor, 0.0, 1.0);
            if ({{MaterialShaderContract.SrgbOutput}} != 0) {
                litColor = linearToSrgb(litColor);
            }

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
        layout(location = {{MaterialShaderContract.VertexColorAttributeLocation}}) in vec4 aColor;

        uniform mat4 {{MaterialShaderContract.ViewProj}};
        uniform mat4 {{MaterialShaderContract.Model}};
        uniform vec4 {{MaterialShaderContract.ExpressionST}};
        uniform int {{MaterialShaderContract.UseSkinning}};
        uniform mat4 {{MaterialShaderContract.Bones}}[{{MaxGpuBones}}];
        uniform float {{MaterialShaderContract.OutlineWidth}};
        uniform int {{MaterialShaderContract.OutlineWidthMode}};
        uniform float {{MaterialShaderContract.ViewportHeight}};

        out vec2 vTexCoord;
        out float vAlpha;
        out vec3 vWorldNormal;

        vec3 safeNorm(vec3 v) {
            float l2 = dot(v, v);
            return l2 > 1e-12 ? v * inversesqrt(l2) : vec3(0.0, 1.0, 0.0);
        }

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
                worldNorm = safeNorm(mat3(skin) * aNormal);
            } else {
                worldPos = ({{MaterialShaderContract.Model}} * localPos).xyz;
                worldNorm = safeNorm(mat3({{MaterialShaderContract.Model}}) * aNormal);
            }

            if ({{MaterialShaderContract.OutlineWidthMode}} == 2) {
                vec4 clipPos = {{MaterialShaderContract.ViewProj}} * vec4(worldPos, 1.0);
                vec2 clipNormal = ({{MaterialShaderContract.ViewProj}} * vec4(worldNorm, 0.0)).xy;
                float len2 = dot(clipNormal, clipNormal);
                vec2 dir = len2 > 1e-12 ? clipNormal * inversesqrt(len2) : vec2(0.0);
                clipPos.xy += dir * ({{MaterialShaderContract.OutlineWidth}} * clipPos.w);
                gl_Position = clipPos;
            } else {
                worldPos += worldNorm * {{MaterialShaderContract.OutlineWidth}};
                gl_Position = {{MaterialShaderContract.ViewProj}} * vec4(worldPos, 1.0);
            }
            vWorldNormal = worldNorm;
            vTexCoord = aTexCoord * {{MaterialShaderContract.ExpressionST}}.xy + {{MaterialShaderContract.ExpressionST}}.zw;
            vAlpha = aColor.a;
        }
        """;

    public static string BuildOutlineFragment(bool isOpenGlEs) => Header(isOpenGlEs) + $$"""
        in vec2 vTexCoord;
        in float vAlpha;
        in vec3 vWorldNormal;

        uniform sampler2D {{MaterialShaderContract.BaseTex}};
        uniform vec4 {{MaterialShaderContract.BaseColor}};
        uniform vec3 {{MaterialShaderContract.OutlineColor}};
        uniform float {{MaterialShaderContract.OutlineLightingMix}};
        uniform vec3 {{MaterialShaderContract.LightDir}};
        uniform vec3 {{MaterialShaderContract.LightColor}};
        uniform int {{MaterialShaderContract.AlphaMode}};
        uniform float {{MaterialShaderContract.AlphaCutoff}};
        uniform int {{MaterialShaderContract.AlphaToCoverage}};
        uniform int {{MaterialShaderContract.SrgbOutput}};

        out vec4 fragColor;

        vec3 linearToSrgb(vec3 c) {
            vec3 x = max(c, vec3(0.0));
            return mix(x * 12.92, 1.055 * pow(x, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), x));
        }

        void main() {
            float alpha = 1.0;
            if ({{MaterialShaderContract.AlphaMode}} == 1) {
                float a = texture({{MaterialShaderContract.BaseTex}}, vTexCoord).a * {{MaterialShaderContract.BaseColor}}.a * vAlpha;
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
            float l2 = dot(vWorldNormal, vWorldNormal);
            vec3 n = l2 > 1e-12 ? vWorldNormal * inversesqrt(l2) : vec3(0.0, 1.0, 0.0);
            float ll2 = dot({{MaterialShaderContract.LightDir}}, {{MaterialShaderContract.LightDir}});
            vec3 l = ll2 > 1e-12 ? {{MaterialShaderContract.LightDir}} * inversesqrt(ll2) : vec3(0.0, 0.0, 1.0);
            float litFactor = max(0.25, max(0.0, dot(n, l)));
            vec3 color = mix({{MaterialShaderContract.OutlineColor}}, {{MaterialShaderContract.OutlineColor}} * {{MaterialShaderContract.LightColor}} * litFactor, clamp({{MaterialShaderContract.OutlineLightingMix}}, 0.0, 1.0));
            color = clamp(color, 0.0, 1.0);
            if ({{MaterialShaderContract.SrgbOutput}} != 0) {
                color = linearToSrgb(color);
            }
            fragColor = vec4(color * alpha, alpha);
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
