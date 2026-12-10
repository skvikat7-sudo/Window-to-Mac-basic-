// ============================================================================
// PROJECT CRYSTAL - Glossy Apple-Style Liquid Glass Optical Shader (SM 5.0)
// Ultra-clear crystal interior, razor-sharp curved meniscus refraction,
// controlled optical magnification, spectral prism edge dispersion,
// studio glossy specular lip highlights, internal caustic bounce,
// and clean premultiplied-alpha ambient shadows.
// ============================================================================

Texture2D DesktopTexture : register(t0);
SamplerState LinearClamp : register(s0);

struct GlassShapeGPU
{
    float4 Rect;        // x, y, width, height (in window-local pixels)
    float4 Params;      // x: cornerRadius, y: squirclePower, z: hoverGlow, w: bevelScale
    float4 Tint;        // rgb: custom tint override, w: shapeOpacity (0..1 animation alpha)
};

cbuffer GlassConstants : register(b0)
{
    float2 WindowSize;
    float2 WindowOrigin;
    float2 DesktopSize;
    float2 MousePos;

    float Transparency;
    float RefractionIntensity;
    float DistortionStrength;
    float Magnification;

    float BlurRadius;
    float ChromaticAberration;
    float TintOpacity;
    float ReflectionIntensity;

    float EdgeLighting;
    float Depth;
    float TimeSeconds;
    float IsDarkAppearance;

    float4 GlobalTintColor;
    int ShapeCount;
    float HighVisibilityEdges;
    float HasBackdropTexture;
    float Padding;

    GlassShapeGPU Shapes[16];
};

struct VSOut
{
    float4 Pos : SV_POSITION;
    float2 UV  : TEXCOORD0;
};

VSOut VS(uint id : SV_VertexID)
{
    VSOut o;
    o.UV = float2((id << 1) & 2, id & 2);
    o.Pos = float4(o.UV * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
    return o;
}

float smoothMax(float a, float b, float k)
{
    float h = clamp(0.5 + 0.5 * (a - b) / max(k, 0.001), 0.0, 1.0);
    return lerp(b, a, h) + k * h * (1.0 - h);
}

float sdSquircleBox(float2 p, float2 halfSize, float radius, float power)
{
    float r = min(radius, min(halfSize.x, halfSize.y));
    float2 inner = max(halfSize - r, float2(0.0, 0.0));
    float2 q = abs(p) - inner;
    float2 clampedQ = max(q, float2(0.0, 0.0));
    float cornerDist = 0.0;
    if (clampedQ.x > 0.0 || clampedQ.y > 0.0)
    {
        float pExp = clamp(power, 2.0, 4.0);
        cornerDist = pow(pow(clampedQ.x, pExp) + pow(clampedQ.y, pExp), 1.0 / pExp);
    }
    float interior = min(smoothMax(q.x, q.y, max(3.5, r * 0.65)), 0.0);
    return cornerDist + interior - r;
}

float evalShapeSdf(float2 px, GlassShapeGPU s)
{
    float2 center = s.Rect.xy + s.Rect.zw * 0.5;
    float2 halfSize = max(s.Rect.zw * 0.5, float2(1.0, 1.0));
    return sdSquircleBox(px - center, halfSize, s.Params.x, s.Params.y);
}

float sdSmoothBevelBox(float2 px, GlassShapeGPU s)
{
    float2 center = s.Rect.xy + s.Rect.zw * 0.5;
    float2 halfSize = max(s.Rect.zw * 0.5, float2(1.0, 1.0));
    float r = min(s.Params.x, min(halfSize.x, halfSize.y));
    float2 q = abs(px - center) - (halfSize - r);
    return length(max(q, float2(0.0, 0.0))) + min(max(q.x, q.y), 0.0) - r;
}

float crystalHeight(float d, float bevelWidth)
{
    if (d >= 0.0) return 0.0;
    float t = saturate((-d) / max(bevelWidth, 1.0));
    return sin(t * 1.5707963);
}

float3 sampleDesktopFiltered(float2 uv, float blurPx, float2 texelSize)
{
    uv = clamp(uv, texelSize * 0.5, 1.0 - texelSize * 0.5);
    if (blurPx <= 0.45)
    {
        return DesktopTexture.SampleLevel(LinearClamp, uv, 0).rgb;
    }

    // Smooth 9-tap Vogel golden-angle optical crystal diffusion (eliminates square cross echoes)
    static const float2 vogelDirs[8] = {
        float2( 1.0000,  0.0000),
        float2(-0.7374,  0.6755),
        float2( 0.0875, -0.9962),
        float2( 0.6088,  0.7934),
        float2(-0.9848, -0.1736),
        float2( 0.8526, -0.5225),
        float2(-0.2756,  0.9613),
        float2(-0.4540, -0.8910)
    };
    static const float vogelRadii[8] = { 0.38, 0.52, 0.63, 0.72, 0.80, 0.87, 0.94, 1.00 };

    float3 sum = DesktopTexture.SampleLevel(LinearClamp, uv, 0).rgb * 1.65;
    float weightSum = 1.65;
    float2 radiusUV = texelSize * blurPx;

    [unroll]
    for (int i = 0; i < 8; i++)
    {
        float r = vogelRadii[i];
        float w = 1.10 - 0.52 * r;
        float2 sampleUV = clamp(uv + vogelDirs[i] * (r * radiusUV), texelSize * 0.5, 1.0 - texelSize * 0.5);
        sum += DesktopTexture.SampleLevel(LinearClamp, sampleUV, 0).rgb * w;
        weightSum += w;
    }
    return sum / weightSum;
}

float4 PS(VSOut input) : SV_TARGET
{
    float2 px = input.UV * WindowSize;
    float2 texel = 1.0 / max(DesktopSize, float2(1.0, 1.0));

    if (ShapeCount <= 0)
        return float4(0, 0, 0, 0);

    int bestIdx = 0;
    float minD = 1e6;
    float maxCoverage = 0.0;
    bool foundInside = false;
    float shadowAccum = 0.0;
    float shadowSpread = max(6.0, 15.0 * Depth);
    float shadowShift = abs(4.5 * Depth);
    float cullMargin = shadowSpread + shadowShift + 2.0;
    bool anyNear = false;

    [loop]
    for (int i = 0; i < ShapeCount; i++)
    {
        if (Shapes[i].Tint.w <= 0.005 || Shapes[i].Rect.z <= 1.0 || Shapes[i].Rect.w <= 1.0)
            continue;

        float4 rect = Shapes[i].Rect;
        if (px.x < rect.x - cullMargin || px.x > rect.x + rect.z + cullMargin ||
            px.y < rect.y - cullMargin || px.y > rect.y + rect.w + cullMargin)
            continue;

        anyNear = true;
        float d = evalShapeSdf(px, Shapes[i]);
        float sAlpha = saturate(Shapes[i].Tint.w);
        maxCoverage = max(maxCoverage, smoothstep(0.75, -0.75, d) * sAlpha);

        if (d <= 0.0)
        {
            bestIdx = i;
            minD = d;
            foundInside = true;
        }
        else if (!foundInside && d < minD)
        {
            minD = d;
            bestIdx = i;
        }

        if (d > -0.5 && d < shadowSpread + shadowShift + 1.5)
        {
            float2 shadowPx = px - float2(0.0, 4.5 * Depth);
            float dShad = evalShapeSdf(shadowPx, Shapes[i]);
            float sMask = smoothstep(shadowSpread, -1.5, dShad);
            shadowAccum = max(shadowAccum, sMask * sAlpha);
        }
    }

    if (!anyNear)
        return float4(0, 0, 0, 0);

    if (foundInside)
        shadowAccum = 0.0;

    GlassShapeGPU shape = Shapes[bestIdx];
    float shapeAlpha = saturate(shape.Tint.w);
    if (shapeAlpha <= 0.005 && maxCoverage <= 0.001)
        return float4(0, 0, 0, 0);

    float coverage = maxCoverage;

    // Outside crystal: clean, refined drop shadow
    if (coverage <= 0.001)
    {
        float shadowAlpha = shadowAccum * 0.22 * saturate(Depth);
        return float4(0.0, 0.0, 0.0, shadowAlpha);
    }

    // 1. Lush C1-smooth convex liquid-crystal bubble dome & meniscus bevel
    float minDim = min(shape.Rect.z, shape.Rect.w);
    float maxCornerBevel = max(5.0, min(shape.Params.x * 0.88, minDim * 0.28));
    float bevelWidth = clamp(minDim * 0.24 * max(0.40, Depth) * max(0.40, shape.Params.w), 5.0, min(19.0, maxCornerBevel));
    float thinBarScale = clamp(minDim / 52.0, 0.48, 1.0);

    float eps = 1.4;
    float2 bevelGrad = float2(0.0, 0.0);
    if (minD > -(bevelWidth + eps + 4.0))
    {
        float hR = crystalHeight(sdSmoothBevelBox(px + float2(eps, 0.0), shape), bevelWidth);
        float hL = crystalHeight(sdSmoothBevelBox(px - float2(eps, 0.0), shape), bevelWidth);
        float hU = crystalHeight(sdSmoothBevelBox(px + float2(0.0, eps), shape), bevelWidth);
        float hD = crystalHeight(sdSmoothBevelBox(px - float2(0.0, eps), shape), bevelWidth);
        bevelGrad = float2(hR - hL, hU - hD) / (2.0 * eps);
    }
    float2 bevelSlope = bevelGrad * bevelWidth * 0.84;

    float2 shapeCenter = shape.Rect.xy + shape.Rect.zw * 0.5;
    float2 shapeHalf = max(shape.Rect.zw * 0.5, float2(1.0, 1.0));
    float2 rel = (px - shapeCenter) / shapeHalf;

    // Convex liquid-droplet dome curvature across the bubble surface
    float domeFalloff = saturate(1.0 - 0.26 * dot(rel, rel));
    float2 domeSlope = -rel * 0.30 * domeFalloff;

    float edgeTaper = smoothstep(0.0, bevelWidth * 1.25, -minD);

    float distStrength = DistortionStrength * (0.65 + 0.35 * Depth);
    float2 rawN = bevelSlope * (1.20 * distStrength) + domeSlope * (0.42 * distStrength);
    float rawMag = length(rawN);
    float2 nXY = (rawMag > 1.85) ? (rawN * (1.85 / rawMag)) : rawN;
    float3 N = normalize(float3(-nXY.x, -nXY.y, 1.0));
    float3 V = float3(0.0, 0.0, 1.0);

    // 2-5. Resolve Liquid Crystal transmission body cleanly for both live backdrop capture & native DWM transparency
    float2 desktopPx = WindowOrigin + px;
    bool hasBackdrop = HasBackdropTexture >= 0.5 && !any(desktopPx < 0.0) && !any(desktopPx >= DesktopSize);

    float3 activeTint = (length(shape.Tint.rgb) > 0.002) ? shape.Tint.rgb : GlobalTintColor.rgb;
    float3 crystalBody = float3(0.0, 0.0, 0.0);
    float outAlphaBase = coverage;
    float specularScale = 1.0;

    if (hasBackdrop)
    {
        float2 baseUV = desktopPx / DesktopSize;
        float2 centerDesktopUV = (WindowOrigin + shapeCenter) / DesktopSize;

        float effectiveMag = lerp(1.0, Magnification, 0.35 + 0.65 * edgeTaper);
        float2 magnifiedUV = centerDesktopUV + (baseUV - centerDesktopUV) / max(0.60, effectiveMag);

        float refractPx = min(34.0, 22.0 * RefractionIntensity * (0.55 + 0.45 * Depth)) * thinBarScale;
        float2 refractedUV = magnifiedUV + (-nXY * refractPx) * texel;

        // 3. Spectral Dispersion strictly on curved meniscus gradient (keeps text crisp!)
        float curvatureMag = length(nXY);
        float dispersionPx = ChromaticAberration * (1.35 * curvatureMag + 0.05);
        float2 dispDir = (curvatureMag > 0.002) ? normalize(nXY) : float2(0.0, 0.0);
        float2 dispUV = dispDir * dispersionPx * texel;

        // Preserve optical sharpness near crystal edges; silky 9-tap Vogel diffusion inside crystal body
        float interiorBlur = BlurRadius * lerp(0.18, 1.0, edgeTaper);
        float3 refractedG = sampleDesktopFiltered(refractedUV, interiorBlur, texel);
        float3 refractedColor = refractedG;
        if (dispersionPx >= 0.15)
        {
            float rbBlur = (interiorBlur > 1.4) ? interiorBlur : 0.0;
            float refractedR = sampleDesktopFiltered(refractedUV - dispUV, rbBlur, texel).r;
            float refractedB = sampleDesktopFiltered(refractedUV + dispUV, rbBlur, texel).b;
            refractedColor = float3(refractedR, refractedG.g, refractedB);
        }

        // Rich crystal vibrancy & clarity boost (never washes out underlying app colors to flat grey!)
        float luma = dot(refractedColor, float3(0.299, 0.587, 0.114));
        refractedColor = lerp(float3(luma, luma, luma), refractedColor, 1.20);

        // 4. Crisp Internal Rim Caustic Bounce (tightened to outer rim so center stays crystal clear!)
        float rimMask = 1.0 - saturate(-minD / max(bevelWidth * 0.85, 1.0));
        if (rimMask > 0.001 && ReflectionIntensity > 0.001)
        {
            float2 bounceUV = refractedUV + (bevelSlope * 12.0 * texel);
            float3 bounceSample = DesktopTexture.SampleLevel(LinearClamp, clamp(bounceUV, texel, 1.0 - texel), 0).rgb;
            refractedColor = lerp(refractedColor, bounceSample * 1.22 + 0.03, rimMask * rimMask * 0.30 * ReflectionIntensity);
        }

        // 5. True Liquid Crystal Transmission Body
        float bgLuma = dot(refractedColor, float3(0.299, 0.587, 0.114));
        float darkFactor = saturate(1.0 - bgLuma * 4.2);
        float deepBlackMask = saturate(1.0 - bgLuma * 12.0);
        float3 adaptiveBase = lerp(float3(0.97, 0.99, 1.0), float3(0.07, 0.10, 0.15), IsDarkAppearance * 0.88);
        float3 tintedAdaptive = activeTint * lerp(1.0, 0.28, IsDarkAppearance * darkFactor);
        float3 glassTint = lerp(adaptiveBase, tintedAdaptive, 0.42);

        float bodyTintMix = clamp(TintOpacity * 0.42 + (1.0 - Transparency) * 0.38 + deepBlackMask * 0.09, 0.012, 0.38);
        crystalBody = lerp(refractedColor, glassTint, bodyTintMix);

        // Focused curved-meniscus studio sheen & deep-black floor guard
        float darkAmbient = darkFactor * (0.042 + 0.042 * ReflectionIntensity);
        float skySlope = saturate(0.50 - rel.y * 0.85);
        float bottomBounce = smoothstep(0.05, 0.95, rel.y) * 0.82;
        float3 studioGlaze = lerp(float3(0.68, 0.84, 1.0), float3(0.95, 0.98, 1.0), 0.55)
            * ((skySlope * skySlope * 0.65 + bottomBounce * bottomBounce * 0.95) * darkAmbient);
        float edgeCurveWeight = 0.68 + 0.46 * abs(rel.y);
        float3 blackFloorSlate = lerp(float3(0.115, 0.145, 0.195), float3(0.088, 0.110, 0.152), IsDarkAppearance);
        float3 zeroFloorGlow = deepBlackMask * lerp(blackFloorSlate, tintedAdaptive * 0.22, 0.24) * edgeCurveWeight;
        crystalBody += studioGlaze + zeroFloorGlow;
    }
    else
    {
        // DWM blends this premultiplied Liquid Crystal layer over live desktop windows.
        // Preserve ultra-clean interior transparency while rendering full 3D meniscus crystal optics on edges & contours!
        float bodyAlpha = saturate(1.0 - Transparency + TintOpacity * Transparency);
        float3 adaptiveBase = lerp(float3(0.96, 0.98, 1.0), float3(0.07, 0.10, 0.15), IsDarkAppearance * 0.88);
        float3 tintedAdaptive = activeTint * lerp(1.0, 0.34, IsDarkAppearance);
        float3 glassTint = lerp(adaptiveBase, tintedAdaptive, 0.40);

        float skySlope = saturate(0.52 - rel.y * 0.88);
        float rimBand = 1.0 - smoothstep(0.0, max(bevelWidth * 0.95, 2.0), -minD);
        float3 meniscusPrism = lerp(float3(0.48, 0.86, 1.0), float3(0.76, 0.68, 1.0), saturate(0.5 + nXY.x * 0.42))
            * (rimBand * saturate(ChromaticAberration) * 0.16);

        crystalBody = (glassTint + float3(0.72, 0.88, 1.0) * (skySlope * skySlope * 0.045 * ReflectionIntensity)) * bodyAlpha + meniscusPrism;
        outAlphaBase = bodyAlpha;
        specularScale = 0.92;
    }

    // 6. Glossy Liquid Bubble Specular Coat, Dual Meniscus Catchlights & Internal Rim Reflections
    float NdotV = saturate(dot(N, V));
    float invNdotV = 1.0 - NdotV;
    float fresnel = invNdotV * invNdotV * invNdotV;

    float3 keyLight = normalize(float3(-0.46, -0.82, 0.48));
    float3 fillLight = normalize(float3(0.55, 0.78, 0.40));
    float keySpec = pow(saturate(dot(N, normalize(keyLight + V))), 64.0);
    float fillSpec = pow(saturate(dot(N, normalize(fillLight + V))), 32.0);

    float glossSweep = smoothstep(0.45, -0.85, rel.y) * smoothstep(bevelWidth * 1.10, 0.0, -minD) * 0.28;
    float bottomCaustic = smoothstep(0.30, 0.95, rel.y) * smoothstep(bevelWidth * 1.25, 1.2, -minD) * 0.20;

    float outerLip = smoothstep(1.5, 0.0, -minD) * (0.72 + 0.28 * HighVisibilityEdges);
    float innerRim = smoothstep(1.8, 3.6, -minD) * smoothstep(6.0, 3.6, -minD) * 0.30;
    float topLip = saturate(-N.y * 0.85 + 0.36) * outerLip;
    float bottomLip = saturate(N.y * 0.76 + 0.28) * outerLip * 0.48;

    float3 specularHighlights =
        (float3(1.0, 1.0, 1.0) * ((keySpec * 0.84 + fillSpec * 0.32 + glossSweep) * ReflectionIntensity) +
         float3(0.86, 0.95, 1.0) * (bottomCaustic * ReflectionIntensity) +
         float3(0.95, 0.98, 1.0) * ((fresnel * 0.56 * ReflectionIntensity) + (outerLip * 0.38 + topLip * 0.48 + bottomLip + innerRim) * EdgeLighting)) * specularScale;

    float hoverLift = shape.Params.z * 0.055;
    float3 finalRgb = crystalBody + specularHighlights + float3(hoverLift, hoverLift * 1.04, hoverLift * 1.08) * (hasBackdrop ? 1.0 : outAlphaBase + 0.35);

    if (!hasBackdrop)
    {
        float specLum = saturate(max(specularHighlights.r, max(specularHighlights.g, specularHighlights.b)));
        float glassAlpha = saturate(max(outAlphaBase, outAlphaBase * 0.65 + specLum * 0.92 + hoverLift * 0.8));
        float3 premult = min(finalRgb, glassAlpha.xxx) * coverage;
        float outAlpha = saturate(glassAlpha * coverage + shadowAccum * 0.24 * saturate(Depth) * (1.0 - coverage));
        return float4(saturate(premult), outAlpha);
    }

    // Clean premultiplied alpha output with soft floating shadow depth
    float outAlpha = saturate(coverage + shadowAccum * 0.25 * saturate(Depth) * (1.0 - coverage));
    float3 premultRgb = finalRgb * coverage;

    return float4(saturate(premultRgb), outAlpha);
}
