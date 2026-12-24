// <copyright file="CrtShaderSksl.cs" company="Bad Mango Solutions">
// Copyright (c) Bad Mango Solutions. All rights reserved.
// </copyright>

namespace BadMango.Emulator.Rendering.Avalonia;

/// <summary>
/// Immutable SkSL source for the single-pass CRT display shader.
/// </summary>
internal static class CrtShaderSksl
{
    /// <summary>
    /// Gets the runtime-effect source. Width and height are uniforms; nothing is hard-coded to 560×192.
    /// </summary>
    internal static readonly string Source =
        """
        uniform shader uScreen;
        uniform float2 uSrcSize;
        uniform float2 uDstSize;
        uniform float uRenderScaling;
        uniform float uGlow;
        uniform float uCurvature;
        uniform float uMask;
        uniform float uMaskStyle;
        uniform float uMonochrome;

        const float kGlowGain = 0.65;
        const float kCurvatureScale = 0.18;
        const float kMaskPeak = 0.35;
        const float kMonoTint = 0.35;

        half4 sampleScreen(float2 srcPx) {
            float2 maxPx = max(uSrcSize - float2(1.0), float2(0.0));
            return uScreen.eval(clamp(srcPx, float2(0.0), maxPx));
        }

        half3 glowKernel(float2 src, float radius) {
            float2 dx = float2(radius, 0.0);
            float2 dy = float2(0.0, radius);
            half3 sum = sampleScreen(src).rgb * 4.0;
            sum += sampleScreen(src - dx).rgb * 2.0;
            sum += sampleScreen(src + dx).rgb * 2.0;
            sum += sampleScreen(src - dy).rgb * 2.0;
            sum += sampleScreen(src + dy).rgb * 2.0;
            sum += sampleScreen(src - dx - dy).rgb;
            sum += sampleScreen(src + dx - dy).rgb;
            sum += sampleScreen(src - dx + dy).rgb;
            sum += sampleScreen(src + dx + dy).rgb;
            return sum / 16.0;
        }

        half4 main(float2 fragCoord) {
            float2 dstSize = max(uDstSize, float2(1.0));
            float2 uv = fragCoord / dstSize;
            float k = uCurvature * kCurvatureScale;
            float2 c = (uv * 2.0) - 1.0;
            float r2 = dot(c, c);
            float2 warped = c * (1.0 + (k * r2));
            float2 uv2 = (warped * 0.5) + 0.5;
            if (uv2.x < 0.0 || uv2.x > 1.0 || uv2.y < 0.0 || uv2.y > 1.0) {
                return half4(0.0, 0.0, 0.0, 1.0);
            }

            float2 src = uv2 * uSrcSize;
            half4 source = sampleScreen(src);
            half3 color = source.rgb;
            if (uGlow > 0.0) {
                float radius = 1.0 + (2.0 * uGlow);
                half3 glow = max(glowKernel(src, radius) - source.rgb, half3(0.0));
                color = clamp(source.rgb + (glow * uGlow * kGlowGain), half3(0.0), half3(1.0));
            }

            if (uMask > 0.0) {
                float scaling = max(uRenderScaling, 0.0001);
                float2 logical = fragCoord / scaling;
                float logicalX = logical.x;
                float logicalY = logical.y;
                if (uMaskStyle > 0.5 && mod(floor(logicalY), 2.0) > 0.5) {
                    logicalX += 1.5;
                }

                float stripe = mod(floor(logicalX), 3.0);
                float gap = uMask * kMaskPeak;
                half3 gain = half3(
                    stripe < 0.5 ? 1.0 : (1.0 - gap),
                    (stripe >= 0.5 && stripe < 1.5) ? 1.0 : (1.0 - gap),
                    stripe >= 1.5 ? 1.0 : (1.0 - gap));
                if (uMonochrome > 0.5) {
                    half3 stripeRgb = stripe < 0.5
                        ? half3(1.0, 0.0, 0.0)
                        : (stripe < 1.5 ? half3(0.0, 1.0, 0.0) : half3(0.0, 0.0, 1.0));
                    color = mix(color, color * stripeRgb, half(kMonoTint));
                }

                color *= gain;
                if (uMaskStyle > 0.5 && fract(logicalY / 2.0) > 0.75) {
                    color *= half(1.0 - gap);
                }
            }

            return half4(clamp(color, half3(0.0), half3(1.0)), 1.0);
        }
        """;
}