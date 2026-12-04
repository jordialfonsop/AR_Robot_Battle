// Real-world occlusion for the game's shaders, from the Quest 3 Depth API (EnvironmentDepthManager).
//
// Per pixel: compare the virtual point's depth with the room's depth map (3x3 taps for smooth edges).
// A real point hides the virtual one when it is more than the tolerance in front of it, so a kart driving behind a
// box on the arena disappears behind it, and one driving in front stays visible. The Quest's depth map gets noisier
// with distance (a few cm at 2 m), so the tolerance, the fade and the surface margin all grow with distance:
// otherwise the arena floor flickers wherever the noisy real floor pokes "in front" of it.
// Two kinds of real points are ignored, because they must never hide game visuals:
//   - the play surface itself (and anything below it): each depth sample is lifted back to a 3D point along the
//     view ray; if it lies within _ARRB_SurfaceMargin of the arena surface (or under it) it's "the table";
//   - the real robots: points inside a robot's footprint (up to 12 cm high) are the robot under its own kart.
// Globals are set every frame by RealWorldOcclusion / RobotVehicles. Active only when the depth manager has
// enabled HARD_OCCLUSION or SOFT_OCCLUSION; otherwise visibility is 1.
#ifndef ARRB_OCCLUSION_INCLUDED
#define ARRB_OCCLUSION_INCLUDED

#include "Packages/com.meta.xr.sdk.core/Shaders/EnvironmentDepth/URP/EnvironmentOcclusionURP.hlsl"

float _ARRB_SurfaceY;          // world height of the arena surface
float _ARRB_SurfaceValid;      // 1 when an arena is set
float _ARRB_SurfaceMargin;     // metres above the surface still counted as surface (depth noise)
float _ARRB_OccTolerance;      // metres the real point must be in front before it starts hiding
float _ARRB_OccSoftness;       // metres over which hiding fades in
float _ARRB_OccNoisePerMetre;  // extra tolerance / fade / surface margin per metre of distance (depth noise)
float4 _ARRB_Robots[4];        // xyz = robot centre on the surface (world), w = radius (0 = unused)

#define ARRB_MAX_ROBOTS 4

bool ARRB_IgnoreEnvironmentPoint(float3 p, float dist)
{
    if (_ARRB_SurfaceValid > 0.5 && p.y < _ARRB_SurfaceY + _ARRB_SurfaceMargin + _ARRB_OccNoisePerMetre * dist) return true;
    [unroll] for (int r = 0; r < ARRB_MAX_ROBOTS; r++)
    {
        float4 rb = _ARRB_Robots[r];
        if (rb.w > 0 && p.y < rb.y + 0.12 && distance(p.xz, rb.xz) < rb.w) return true;
    }
    return false;
}

// 1 = fully visible, 0 = fully behind real objects.
float ARRB_EnvironmentVisibility(float3 positionWS)
{
#if defined(HARD_OCCLUSION) || defined(SOFT_OCCLUSION)
    float4 ds = mul(_EnvironmentDepthReprojectionMatrices[unity_StereoEyeIndex], float4(positionWS, 1.0));
    float2 uv = (ds.xy / ds.w + 1.0) * 0.5;
    if (any(uv < 0.0) || any(uv > 1.0)) return 1.0;
    float virtualDepth = (1.0 / ((ds.z / ds.w) + _EnvironmentDepthZBufferParams.y)) * _EnvironmentDepthZBufferParams.x;

    float3 cam = GetCameraPositionWS();
    float3 ray = positionWS - cam;
    float2 texel = _EnvironmentDepthTexture_TexelSize.xy;
    float noise = _ARRB_OccNoisePerMetre * virtualDepth;
    float tolerance = _ARRB_OccTolerance + noise;
    float softness = max(_ARRB_OccSoftness + noise, 1e-3);

    float visible = 0.0;
    [unroll] for (int i = -1; i <= 1; i++)
    [unroll] for (int j = -1; j <= 1; j++)
    {
        float envDepth = SampleEnvironmentDepthLinear(uv + float2(i, j) * texel);
        float3 envPoint = cam + ray * (envDepth / max(virtualDepth, 1e-4));   // same view ray, real depth
        float inFront = virtualDepth - envDepth;                               // > 0: the real point is closer
        float hidden = ARRB_IgnoreEnvironmentPoint(envPoint, envDepth) ? 0.0
                     : saturate((inFront - tolerance) / softness);
        visible += 1.0 - hidden;
    }
    return visible / 9.0;
#else
    return 1.0;
#endif
}

#endif
