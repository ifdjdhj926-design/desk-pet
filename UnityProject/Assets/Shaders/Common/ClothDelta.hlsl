#ifndef DESKPET_CLOTH_DELTA_INCLUDED
#define DESKPET_CLOTH_DELTA_INCLUDED

#ifdef USE_CLOTH_DELTA
    StructuredBuffer<float3> _ClothDeltaBuffer;
    int _ClothVertexOffset;

    float3 ApplyClothDelta(uint vertexID, float3 positionOS)
    {
        return positionOS + _ClothDeltaBuffer[_ClothVertexOffset + vertexID];
    }
#else
    float3 ApplyClothDelta(uint vertexID, float3 positionOS)
    {
        return positionOS;
    }
#endif

#endif
