// This Source Code Form is subject to the terms of the Mozilla Public
// License, v. 2.0. If a copy of the MPL was not distributed with this
// file, You can obtain one at https://mozilla.org/MPL/2.0/.
#version 460

// The font atlas, or the image of the draw, bound by the pass at sampled
// texture binding 0. IMAGE_ARRAY: the image is a layer of an array.
#ifdef IMAGE_ARRAY
layout(binding = 0) uniform sampler2DArray Atlas;
#else
layout(binding = 0) uniform sampler2D Atlas;
#endif

layout(location = 0) in vec2 vTexCoord;
layout(location = 1) in vec4 vColor;
#ifdef IMAGE
// The layer in the 16 low bits, then: the colors are multiplied by alpha, and
// the target takes sRGB values.
layout(location = 2) flat in int vImage;
#endif
layout(location = 0) out vec4 outColor;

#ifdef IMAGE
vec4 Image()
{
#ifdef IMAGE_ARRAY
    vec4 color = texture(Atlas, vec3(vTexCoord, float(vImage & 0xFFFF)));
#else
    vec4 color = texture(Atlas, vTexCoord);
#endif
    if ((vImage & (1 << 16)) != 0)
    {
        color.rgb /= max(color.a, 1.0 / 255.0);
    }

    if ((vImage & (1 << 17)) != 0)
    {
        color.rgb = mix(color.rgb * 12.92, 1.055 * pow(color.rgb, vec3(1.0 / 2.4)) - 0.055, step(vec3(0.0031308), color.rgb));
    }

    return color;
}
#endif

void main()
{
#ifdef IMAGE
    outColor = vColor * Image();
#else
    outColor = vColor * texture(Atlas, vTexCoord);
#endif
}
