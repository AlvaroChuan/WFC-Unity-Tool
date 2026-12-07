# Map

## Assets/WFC
- Assets/WFC/Cell3D.cs — per-cell MonoBehaviour (list options or ulong bitmask + entropy)
- Assets/WFC/Cell3D.prefab, CellMat.mat — cell GameObject template

## Assets/WFC/Core (asmdef WFC.Core — shared, pure data; design 001)
- Core/Direction.cs — Direction enum (Up=Z+,Down=Z-,Right=X+,Left=X-,Above=Y+,Below=Y-; values are table indices), Opposite/Offset helpers
- Core/TileTables.cs — TileTables.Build(tileset, floor, ceiling): rotated variants (legacy order), Allowed/AllowedMask per direction, Weights, ChooseWeighted (ADR-006); no GameObjects/asset mutation

## Assets/WFC/Tests/Editor (asmdef WFC.Core.Tests, EditMode)
- TileTablesTests.cs — parity vs verbatim legacy preprocessing (all tilesets), symmetry, masks, no asset mutation, choice rule

## Assets/WFC/CPU (baselines, all collapse one cell per step, whole-map restart on contradiction)
- WaveFunction3D.cs — list-based WFC, single-sweep neighbour check
- WaveFunction3DAC3.cs — list-based WFC + AC-3 queue propagation
- WaveFunction3DBitmask.cs — ulong-bitmask WFC (≤64 tiles)
- WaveFunction3DAC3Bitmask.cs — bitmask + AC-3 queue (floor/ceiling seed the queue)
- WaveFunction3DAC4.cs / WaveFunction3DAC4Bitmask.cs — AC-4 (support counts) variants
- Editor/*Editor.cs — inspector buttons (Generate/Stop) for each variant

## Assets/WFC/GPU
- WFCStructs.cs — blittable structs shared with HLSL (list: MAX_NEIGHBOURS=50; bitmask: Uint2 masks)
- WaveFunction3DGPU.cs + Shaders/WFC_shader.compute — list-based, 4x1x4 patch per thread, layer-by-layer, 4 overlapping offset passes
- WaveFunction3DGPUBitmask.cs + Shaders/WFC_shaderBitmask.compute — same patch scheme, bitmask domains
- WaveFunction3DGPUAC3Bitmask.cs + Shaders/WFC_shaderAC3Bitmask.compute — patch scheme + local AC-3 (dirty mask inside patch)
- WaveFunction3DGPUWaveFrontAC3.cs + Shaders/WFC_shaderWaveFrontAC3.compute — global argmin (InterlockedMin), 1 collapse/iter, ping-pong queue propagation via DispatchIndirect
- Editor/*Editor.cs — inspector buttons for GPU variants

## Packages/com.hollowblink.procedural-wfc-3d-map-generator (published tool package)
- Runtime/WaveFunction3DGPU.cs, WaveFunction3DGPUChunks.cs + WFC_shader.compute, WFC_CHUNK_Shader.compute — shipped GPU generator (list-based)
- Runtime/Tile3D.cs, Tileset.cs, Cell3D.cs, GridUtils.cs, WFCStructs.cs — tile/socket data model
- Editor/TIleset_Editor.cs, WFC_Generation_Editor.cs — editor tooling

## Other
- Assets/Resources/Tiles/*, Tilesets/* — tile prefabs and tileset assets (Colis, Mercum, …)
- Assets/Scenes/SampleScene.unity — test scene (very large; serialized generated maps)
