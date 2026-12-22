/*
In additive render mode a black particle is invisible but still costs simulation and fill rate.
Placed at the end of Initialize (after the color has been sampled from the emitter texture),
this kills at spawn every particle darker than the threshold, only when the orb renders in UnlitAdditive.

It tests the particle's own render type (custom attribute renderType, set by RenderTransition.hlsl's RenderTypeInit
at the start of Initialize), so during a render transition a particle born additive is tested and one born opaque is
not. The renderType port is still fed with the group's render type (Orb Buffer slot 24) but is no longer read.
The threshold is set directly on the block port in the graph (not exposed).
*/

#define RENDER_TYPE_UNLIT_ADDITIVE 1 // OrbGroup.RenderType.UnlitAdditive

/// renderType: unused (the particle's own attributes.renderType is tested)
/// threshold: Minimum luminance (linear) to keep a particle in additive mode
void KillDarkParticles(inout VFXAttributes attributes, in float renderType, in float threshold)
{
    if (round(attributes.renderType) != RENDER_TYPE_UNLIT_ADDITIVE) return;

    float luminance = dot(attributes.color, float3(0.2126, 0.7152, 0.0722));
    if (luminance < threshold) attributes.alive = false;
}
