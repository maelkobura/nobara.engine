// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#version 460

layout(binding = 0) uniform sampler2DArray Albedo;

layout(std140, binding = 1) uniform Material
{
    vec4 Color;
    float AlphaCutoff;
    float Shading;
    int AlbedoLayer;
};

layout(location = 0) in vec2 vTexCoord;
layout(location = 1) in vec3 vNormal;
layout(location = 0) out vec4 outColor;

// The shades of the faces of blocks, in sRGB, blended between the axes.
float Shade(vec3 normal)
{
    vec3 weights = normal * normal;
    return pow(dot(weights, vec3(0.6, normal.y > 0.0 ? 1.0 : 0.5, 0.8)), 2.2);
}

void main()
{
    vec4 color = texture(Albedo, vec3(vTexCoord, float(max(AlbedoLayer, 0)))) * Color;
#ifdef ITEM_CUTOUT
    if (color.a < AlphaCutoff)
    {
        discard;
    }
#endif
#ifndef ITEM_TRANSPARENT
    // An icon keeps the alpha it is drawn with.
    color.a = 1.0;
#endif
    color.rgb *= mix(1.0, Shade(normalize(vNormal)), Shading);
    outColor = color;
}
