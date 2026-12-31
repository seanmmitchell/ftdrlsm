// The slots to draw, in the order of the ring. First come first served would be shorter, but then threads that end in another
// order blend overlapping wisps in another order, and a picture could not be made twice.
#include "Common.hlsli"
RWStructuredBuffer<uint> Seen : register(u4);  // the list, and from Which.x on 64 bits for each group of 64 slots: which of them to draw
RWByteAddressBuffer Draws : register(u5);      // Which.y: where the number of vertices goes
groupshared uint part[64];

//! cs_5_0 ListShown
[numthreads(64, 1, 1)] void ListShown(uint3 group : SV_GroupID, uint k : SV_GroupIndex)
{
    uint g = group.x, n = 0, i, was; [loop] for (i = k; i < g; i += 64) n += countbits(Seen[Which.x + i * 2]) + countbits(Seen[Which.x + i * 2 + 1]); // all groups before this one, shared out
    part[k] = n; GroupMemoryBarrierWithGroupSync();
    uint a = Seen[Which.x + g * 2], b = Seen[Which.x + g * 2 + 1], bit = 1u << (k & 31); if (k == 0) Draws.InterlockedAdd(Which.y, (countbits(a) + countbits(b)) * 6, was);
    if (!((k < 32 ? a : b) & bit)) return;
    uint at = k < 32 ? countbits(a & (bit - 1)) : countbits(a) + countbits(b & (bit - 1)); [loop] for (i = 0; i < 64; i++) at += part[i]; Seen[at] = g * 64 + k;
}
