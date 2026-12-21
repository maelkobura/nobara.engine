// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.

// The inputs whose names differ between graphics APIs, for vertex shaders.
// Include it with #include <nobara/renderer/target.glsl>. A source is compiled
// once per API: the build defines NOBARA_VULKAN for Vulkan, and nothing for
// OpenGL.
//
// nobara_VertexIndex: the index of the vertex, base vertex included.
// nobara_InstanceIndex: the index of the instance, first instance included.

#ifdef NOBARA_VULKAN
#define nobara_VertexIndex gl_VertexIndex
#define nobara_InstanceIndex gl_InstanceIndex
#else
#define nobara_VertexIndex gl_VertexID
#define nobara_InstanceIndex (gl_BaseInstance + gl_InstanceID)
#endif
