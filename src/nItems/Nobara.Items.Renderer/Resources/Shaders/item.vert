// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#version 460

// A mesh of nRenderer, with the transform of the object as instance data, and
// the view: the inputs that a pipeline gives to the shaders of materials.
layout(location = 0) in vec3 inPosition;
layout(location = 1) in vec3 inNormal;
layout(location = 2) in vec2 inTexCoord;
layout(location = 4) in mat4 inModel;

layout(std140, binding = 0) uniform View
{
    mat4 ViewProjection;
};

layout(location = 0) out vec2 vTexCoord;
layout(location = 1) out vec3 vNormal;

// A depth prepass and the pass of the colors must compute the same depth.
invariant gl_Position;

void main()
{
    vTexCoord = inTexCoord;
    vNormal = mat3(inModel) * inNormal;
    gl_Position = ViewProjection * (inModel * vec4(inPosition, 1.0));
}
