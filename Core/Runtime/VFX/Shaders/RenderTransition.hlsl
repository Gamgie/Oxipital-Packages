/*
Render transition (OrbGroup.renderTransition): each particle carries its own render type in the custom attribute
renderType (float), and the outputs draw a particle only if its renderType is theirs. A change of render type then
moves the particles over to the new type instead of switching every particle in the same frame.

Orb Buffer layout: [0] dancer count, [1] first dancer index, [2 + k] the group field [InBuffer(k)].
  24: OrbGroup.renderType            the type to reach
  45: OrbGroup.renderTypePrevious    the type being left
  46: OrbGroup.renderProgress        0 = all old .. 1 = all new
  47: OrbGroup.renderLiving          1 = particles already alive switch too (living mode), 0 = only new ones (spawn mode)

Every particle draws one fixed random number from its particleId (the same in Initialize and Update).
Spawn mode: a particle is born with the new type if its number is below the progress, and keeps its type until it dies.
Living mode: in Update, a particle switches to the new type once the progress passes its number.
A renderTransition of 0 is living mode with the progress at 1 at once: every particle switches in the same frame.
*/

// VFX Graph's Sample Buffer nodes on the Orb Buffer declare it as a buffer of "Single" (typeof(float).Name), and one
// buffer cannot be bound with two type usages in a context: the parameter is declared with that same name.
// A macro, not a typedef: HLSL does not convert StructuredBuffer<float> to StructuredBuffer<typedef float>.
#ifndef Single
#define Single float
#endif

#define OXI_RT_GROUP 2
#define OXI_RT_TYPE (OXI_RT_GROUP + 24)
#define OXI_RT_PREVIOUS (OXI_RT_GROUP + 45)
#define OXI_RT_PROGRESS (OXI_RT_GROUP + 46)
#define OXI_RT_LIVING (OXI_RT_GROUP + 47)

// PCG hash of the particle id, in [0, 1)
float OxiRenderTransitionRandom(uint id)
{
    uint state = id * 747796405u + 2891336453u;
    uint word = ((state >> ((state >> 28u) + 4u)) ^ state) * 277803737u;
    word = (word >> 22u) ^ word;
    return (word >> 8) * (1.0 / 16777216.0);
}

/// orbBuffer: the Orb Buffer of the group
void RenderTypeInit(inout VFXAttributes attributes, in StructuredBuffer<Single> orbBuffer)
{
    float progress = orbBuffer[OXI_RT_PROGRESS];
    attributes.renderType = OxiRenderTransitionRandom(attributes.particleId) < progress ? orbBuffer[OXI_RT_TYPE] : orbBuffer[OXI_RT_PREVIOUS];
}

/// orbBuffer: the Orb Buffer of the group
void RenderTypeUpdate(inout VFXAttributes attributes, in StructuredBuffer<Single> orbBuffer)
{
    if (orbBuffer[OXI_RT_LIVING] < 0.5) return;
    if (OxiRenderTransitionRandom(attributes.particleId) < orbBuffer[OXI_RT_PROGRESS])
        attributes.renderType = orbBuffer[OXI_RT_TYPE];
}
