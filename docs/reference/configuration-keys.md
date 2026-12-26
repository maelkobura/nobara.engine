# Configuration keys

This page lists the configuration keys that the modules of this repository
declare, with the module sheet that gives their type, default, bounds, and
effect. How keys are declared, adjusted by a distribution, and stored for the
player is described in [the core page](../../src/Core/README.md#configuration-keys).

## Scopes

| Scope | Who changes the value | Where the value lives |
| --- | --- | --- |
| `user` | The player, within the limits of the distribution | `config/settings.xml` in the data folders |
| `distribution` | The distribution only, in `engine.nobara` | The distribution manifest |

## Keys

| Key | Scope | Module |
| --- | --- | --- |
| `audio.backend` | user | [nAudio](../../src/nAudio/README.md#configuration) |
| `audio.hrtf` | user | [nAudio](../../src/nAudio/README.md#configuration) |
| `audio.maxInstances` | distribution | [nAudio](../../src/nAudio/README.md#configuration) |
| `audio.realVoices` | distribution | [nAudio](../../src/nAudio/README.md#configuration) |
| `blocks.maxStatesPerType` | distribution | [nBlocks](../../src/nBlocks/README.md#configuration) |
| `debug.tools` | distribution | [nDebug](../../src/nDebug/README.md#configuration) |
| `fluid.operationsPerTick` | distribution | [nFluid](../../src/nFluid/README.md#configuration) |
| `fluid.updateRate` | distribution | [nFluid](../../src/nFluid/README.md#configuration) |
| `fluid.updatesPerSecond` | distribution | [nFluid](../../src/nFluid/README.md#configuration) |
| `fluid.updateThreshold` | distribution | [nFluid](../../src/nFluid/README.md#configuration) |
| `frames.backend` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.backgroundFps` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.fullscreenHeight` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.fullscreenRefreshRate` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.fullscreenWidth` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.mode` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `frames.monitor` | user | [nFrames](../../src/nFrames/README.md#configuration) |
| `framesnull.frameRate` | user | [nFrames.Null](../../src/nFrames/README.md#configuration) |
| `graphics.backend` | user | [nGraphics](../../src/nGraphics/README.md#configuration) |
| `graphics.framesInFlight` | distribution | [nGraphics](../../src/nGraphics/README.md#configuration) |
| `graphics.vsync` | user | [nGraphics](../../src/nGraphics/README.md#configuration) |
| `input.invertY` | user | [nInput](../../src/nInput/README.md#configuration) |
| `input.mouseSensitivity` | user | [nInput](../../src/nInput/README.md#configuration) |
| `items.defaultMaxStack` | distribution | [nItems](../../src/nItems/README.md#configuration) |
| `itemsrenderer.alphaThreshold` | distribution | [nItems.Renderer](../../src/nItems/README.md#configuration) |
| `itemsrenderer.iconSize` | distribution | [nItems.Renderer](../../src/nItems/README.md#configuration) |
| `itemsrenderer.iconsPerFrame` | distribution | [nItems.Renderer](../../src/nItems/README.md#configuration) |
| `itemsrenderer.spriteThickness` | distribution | [nItems.Renderer](../../src/nItems/README.md#configuration) |
| `lighting.color` | distribution | [nLighting](../../src/nLighting/README.md#configuration) |
| `lighting.operationsPerTick` | distribution | [nLighting](../../src/nLighting/README.md#configuration) |
| `lighting.save` | distribution | [nLighting](../../src/nLighting/README.md#configuration) |
| `network.address` | user | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.areaMargin` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.encryption` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.handshakeTimeout` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.identityKey` | user | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.maxConnections` | user | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.playerName` | user | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.port` | user | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.rejectionLimit` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `network.timeout` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `networkentities.budget` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `networkentities.interpolationDelay` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `networkvoxel.diffCompressionThreshold` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `networkvoxel.rate` | distribution | [nNetwork](../../src/nNetwork/README.md#configuration) |
| `physics.backend` | distribution | [nPhysics](../../src/nPhysics/README.md#configuration) |
| `physics.substeps` | distribution | [nPhysics](../../src/nPhysics/README.md#configuration) |
| `physics.velocityIterations` | distribution | [nPhysics](../../src/nPhysics/README.md#configuration) |
| `physicsbepu.spreadThreshold` | distribution | [nPhysics.Bepu](../../src/nPhysics/README.md#configuration) |
| `save.backend` | distribution | [nSave](../../src/nSave/README.md#configuration) |
| `save.compressionLevel` | distribution | [nSave](../../src/nSave/README.md#configuration) |
| `save.saveOnStop` | distribution | [nSave](../../src/nSave/README.md#configuration) |
| `ungp.exposure` | distribution | [UNGP](../../src/UNGP/README.md#configuration) |
| `ungp.renderScale` | user | [UNGP](../../src/UNGP/README.md#configuration) |
| `ungp.skyColor` | distribution | [UNGP](../../src/UNGP/README.md#configuration) |
| `ungp.transparentResortAngle` | distribution | [UNGP](../../src/UNGP/README.md#configuration) |
| `ungp.transparentResortDistance` | distribution | [UNGP](../../src/UNGP/README.md#configuration) |
| `voxel.chunkLimit` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.chunksPerTick` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.freezeInactiveDimensions` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.randomTicksPerChunk` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.reducedTickInterval` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.simulationHeight` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.simulationRadius` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.unloadDelay` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.unloadsPerTick` | distribution | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.viewHeight` | user | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `voxel.viewRadius` | user | [nVoxel](../../src/nVoxel/README.md#configuration) |
| `world.jobsPerWorker` | distribution | [nWorld](../../src/nWorld/README.md#configuration) |
| `world.protoChunkLimit` | distribution | [nWorld](../../src/nWorld/README.md#configuration) |
