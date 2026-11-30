cbuffer GenieConstants : register(b0)
{
    float4 WinRect;       // (x, y, width, height) in overlay pixel space
    float4 TargetRect;    // (x, y, width, height) of dock icon OR morph target
    float4 OverlayParams; // (overlayW, overlayH, dockEdge [0=B,1=L,2=R,3=T], progress [0..1])
    float4 EffectParams;  // (mode [0=MeshGenie,1=FullscreenMorph], opacity, sheenStrength, cornerRadius)
    float4 RowSlices[41]; // Canonical slices from GenieMath: (left, right, axisPos, uvV)
};

Texture2D WindowTex : register(t0);
SamplerState SampleClamp : register(s0);

struct VSOut
{
    float4 pos    : SV_POSITION;
    float2 texUV  : TEXCOORD0;
    float2 rectUV : TEXCOORD1;
    float2 sizePx : TEXCOORD2;
};

static const int NUM_COLS = 16;

VSOut VS(uint id : SV_VertexID)
{
    VSOut o;
    float overlayW = max(1.0, OverlayParams.x);
    float overlayH = max(1.0, OverlayParams.y);
    int dockEdge   = (int)(OverlayParams.z + 0.5);
    int mode       = (int)(EffectParams.x + 0.5);

    // Fullscreen triangle for Morph mode
    if (mode == 1)
    {
        float2 uv = float2((id << 1) & 2, id & 2);
        o.texUV  = uv;
        o.rectUV = uv;
        o.sizePx = WinRect.zw;
        o.pos    = float4(uv * float2(2.0, -2.0) + float2(-1.0, 1.0), 0.0, 1.0);
        return o;
    }

    // Genuine 40x16 GPU Grid Mesh driven by GenieMath slices
    uint quadIdx = id / 6u;
    uint vInQuad = id % 6u;

    uint row = quadIdx / (uint)NUM_COLS;
    uint col = quadIdx % (uint)NUM_COLS;

    uint dCol = (vInQuad == 1u || vInQuad == 3u || vInQuad == 4u) ? 1u : 0u;
    uint dRow = (vInQuad == 2u || vInQuad == 4u || vInQuad == 5u) ? 1u : 0u;

    uint r = min(40u, row + dRow);
    uint c = col + dCol;

    float u = (float)c / (float)NUM_COLS;
    float4 slice = RowSlices[r];
    float px = lerp(slice.x, slice.y, u);
    float py = slice.z;
    float v  = slice.w;

    float2 screenPos;
    float2 sampleUV;
    if (dockEdge == 1) // Left dock
    {
        screenPos = float2(overlayW - py, px);
        sampleUV  = float2(1.0 - v, u);
    }
    else if (dockEdge == 2) // Right dock
    {
        screenPos = float2(py, px);
        sampleUV  = float2(v, u);
    }
    else if (dockEdge == 3) // Top dock
    {
        screenPos = float2(px, overlayH - py);
        sampleUV  = float2(u, 1.0 - v);
    }
    else // Bottom dock
    {
        screenPos = float2(px, py);
        sampleUV  = float2(u, v);
    }

    float2 ndc = float2((screenPos.x / overlayW) * 2.0 - 1.0, 1.0 - (screenPos.y / overlayH) * 2.0);
    o.pos    = float4(ndc, 0.0, 1.0);
    o.texUV  = sampleUV;
    o.rectUV = float2(u, v);
    o.sizePx = float2(max(2.0, slice.y - slice.x), max(2.0, RowSlices[40].z - RowSlices[0].z));
    return o;
}

float RoundedRectMask(float2 p, float2 size, float radius)
{
    float r = min(radius, min(size.x, size.y) * 0.5);
    float2 q = abs(p - size * 0.5) - (size * 0.5 - r);
    float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - r;
    return 1.0 - smoothstep(-0.75, 0.75, d);
}

float4 PS(VSOut input) : SV_TARGET
{
    float overlayW = OverlayParams.x;
    float overlayH = OverlayParams.y;
    float progress = saturate(OverlayParams.w);
    int mode       = (int)(EffectParams.x + 0.5);
    float globalOp = EffectParams.y;
    float sheenAmt = EffectParams.z;
    float cornerR  = EffectParams.w;

    // ---------------------------------------------------------
    // MODE 1: Smooth GPU Window Morph (Maximize / Restore / Snap)
    // ---------------------------------------------------------
    if (mode == 1)
    {
        float2 pixelPos = input.texUV * float2(overlayW, overlayH);
        float4 cur = lerp(WinRect, TargetRect, progress);
        float2 localP = pixelPos - cur.xy;
        float2 uv = localP / max(float2(1.0, 1.0), cur.zw);

        float shadowPad = 18.0;
        float2 shP = localP + float2(0.0, -4.0);
        float shMask = 0.0;
        if (shP.x > -shadowPad && shP.x < cur.z + shadowPad && shP.y > -shadowPad && shP.y < cur.w + shadowPad)
        {
            float2 q = abs(shP - cur.zw * 0.5) - (cur.zw * 0.5 - cornerR);
            float d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0) - cornerR;
            shMask = exp(-max(d, 0.0) * 0.085) * 0.28 * globalOp;
        }

        if (uv.x < 0.0 || uv.x > 1.0 || uv.y < 0.0 || uv.y > 1.0)
            return float4(0.0, 0.0, 0.0, shMask);

        float rMask = RoundedRectMask(localP, cur.zw, cornerR);
        float3 col = WindowTex.Sample(SampleClamp, uv).rgb;
        float midPulse = sin(progress * 3.14159265);
        col += sheenAmt * 0.06 * midPulse;

        float a = rMask * globalOp;
        float outA = max(a, shMask * (1.0 - a));
        return float4(col * a, outA);
    }

    // ---------------------------------------------------------
    // MODE 0: Genuine 40x16 Genie Mesh Fragment
    // ---------------------------------------------------------
    float2 ruv = input.rectUV;
    float2 fw  = max(fwidth(ruv), float2(0.0005, 0.0005));

    float edgeAA = smoothstep(0.0, fw.x * 1.15, ruv.x) * smoothstep(1.0, 1.0 - fw.x * 1.15, ruv.x)
                 * smoothstep(0.0, fw.y * 1.15, ruv.y) * smoothstep(1.0, 1.0 - fw.y * 1.15, ruv.y);

    // Analytic rounded corners along the deformed mesh surface
    float curCorner = cornerR * (1.0 - 0.55 * progress);
    float2 localApprox = ruv * input.sizePx;
    float cornerMask = RoundedRectMask(localApprox, input.sizePx, curCorner);

    float3 col = WindowTex.Sample(SampleClamp, saturate(input.texUV)).rgb;

    // Subtle specular funnel highlight + crisp edge rim during high curvature
    float motionPulse = sin(progress * 3.14159265);
    float centerSheen = pow(saturate(1.0 - abs(ruv.x - 0.5) * 2.0), 2.2);
    col += float3(0.92, 0.96, 1.0) * (centerSheen * motionPulse * sheenAmt * 0.07);

    float endFade = 1.0 - smoothstep(0.88, 1.0, progress);
    float a = edgeAA * cornerMask * endFade * globalOp;
    return float4(col * a, a);
}
