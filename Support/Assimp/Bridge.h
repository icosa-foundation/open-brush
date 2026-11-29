// Copyright 2026 The Open Brush Authors. Licensed under the Apache License,
// Version 2.0.
#pragma once
#include <stdint.h>
#if defined(_WIN32)
#define OB_FBX_API __declspec(dllexport)
#else
#define OB_FBX_API __attribute__((visibility("default")))
#endif
#ifdef __cplusplus
extern "C" {
#endif
typedef struct ObFbxMesh {
    int32_t vertices, indices, material;
    const float *positions, *normals, *tangents, *bitangents, *colors;
    const float *uv0, *uv1, *uv2, *uv3, *uv4, *uv5, *uv6, *uv7;
    const uint32_t *triangles;
} ObFbxMesh;
typedef struct ObFbxMaterial {
    float color[4], emission[3], metallic, roughness;
    const char *name, *texture, *normal_texture, *blend_mode;
    float specular[3], shininess, normal_scale, occlusion_strength, alpha_cutoff;
    int32_t two_sided, alpha_mode;
    float specular_strength;
    float bump_scale;
    int32_t properties; // 1: authored specular colour, 2: metallic, 4: roughness, 8: shininess
} ObFbxMaterial;

// Stable bridge slots, independent of Assimp's aiTextureType values.
typedef enum ObMaterialSlot {
    OB_BASE_COLOR,
    OB_NORMAL,
    OB_EMISSION,
    OB_METALLIC,
    OB_ROUGHNESS,
    OB_OCCLUSION,
    OB_OPACITY,
    OB_SPECULAR,
    OB_SHININESS,
    OB_METALLIC_ROUGHNESS,
    OB_HEIGHT,
    OB_CLEARCOAT,
    OB_CLEARCOAT_ROUGHNESS,
    OB_CLEARCOAT_NORMAL,
    OB_SHEEN_COLOR,
    OB_SHEEN_ROUGHNESS,
    OB_TRANSMISSION,
    OB_THICKNESS,
    OB_ANISOTROPY,
    OB_SPECULAR_WEIGHT,
    OB_MATERIAL_SLOTS
} ObMaterialSlot;
typedef struct ObMaterialTexture {
    const char *path;
    int32_t uv_channel, wrap_u, wrap_v, mapping, flags;
    float offset[2], scale[2], rotation, strength;
    int32_t operation, layers;
    float axis[3];
} ObMaterialTexture;
typedef struct ObMaterialExtensions {
    float clearcoat, clearcoat_roughness, clearcoat_normal_scale;
    float sheen[3], sheen_roughness, transmission, thickness;
    float attenuation[3], attenuation_distance, ior, anisotropy, anisotropy_rotation, specular_weight;
    int32_t flags; // 1: IOR supplied, 2: KHR specular factor supplied, 4: unlit
} ObMaterialExtensions;

typedef struct ObFbxNode {
    int32_t parent, mesh_count;
    const uint32_t *meshes;
    const float *matrix;
    const char *name;
} ObFbxNode;
typedef struct ObFbxSettings {
    float unit_meters;
    int32_t right_axis, right_sign, up_axis, up_sign, front_axis, front_sign;
} ObFbxSettings;
typedef struct ObFbxTexture {
    int32_t width, height, bytes;
    const uint8_t *data;
} ObFbxTexture;
OB_FBX_API int32_t ob_fbx_abi(void);
OB_FBX_API const char *ob_fbx_error(void);
OB_FBX_API int32_t ob_assimp_supports_extension(const char *extension);
OB_FBX_API void *ob_fbx_load(const char *path);
OB_FBX_API void *ob_fbx_create(void);
OB_FBX_API void ob_fbx_release(void *handle);
OB_FBX_API int32_t ob_fbx_counts(void *handle, int32_t *meshes, int32_t *materials, int32_t *nodes);
OB_FBX_API int32_t ob_fbx_settings(void *handle, ObFbxSettings *settings);
OB_FBX_API int32_t ob_fbx_mesh(void *handle, int32_t index, ObFbxMesh *mesh);
OB_FBX_API int32_t ob_fbx_material(void *handle, int32_t index, ObFbxMaterial *material);
// Returns 1 for a texture, 0 when absent, -1 on error. Buffers belong to the
// scene.
OB_FBX_API int32_t ob_fbx_material_texture(void *handle, int32_t material, int32_t slot, ObMaterialTexture *texture);
OB_FBX_API int32_t ob_fbx_set_material_texture(void *handle, int32_t material, int32_t slot,
                                               const ObMaterialTexture *texture);
OB_FBX_API int32_t ob_material_texture_layer(void *handle, int32_t material, int32_t slot, int32_t layer,
                                             ObMaterialTexture *texture);
OB_FBX_API int32_t ob_set_material_texture_layer(void *handle, int32_t material, int32_t slot, int32_t layer,
                                                 const ObMaterialTexture *texture);
OB_FBX_API int32_t ob_material_extensions(void *handle, int32_t material, ObMaterialExtensions *extensions);
OB_FBX_API int32_t ob_set_material_extensions(void *handle, int32_t material, const ObMaterialExtensions *extensions);
OB_FBX_API int32_t ob_set_mesh_uv(void *handle, int32_t mesh, int32_t channel, int32_t vertices, const float *uv);
OB_FBX_API int32_t ob_fbx_set_material_details(void *handle, int32_t material, const ObFbxMaterial *details);
OB_FBX_API int32_t ob_fbx_node(void *handle, int32_t index, ObFbxNode *node);
OB_FBX_API int32_t ob_fbx_texture(void *handle, const char *path, ObFbxTexture *texture);
OB_FBX_API int32_t ob_fbx_add_material(void *handle, const char *name, const float *color, const float *emission,
                                       float metallic, float roughness, const char *blend, const char *texture,
                                       const char *normal_texture);
OB_FBX_API int32_t ob_fbx_add_mesh(void *handle, const char *name, int32_t material, int32_t vertices, int32_t indices,
                                   const float *positions, const float *normals, const float *tangents,
                                   const float *colors, const float *uv0, const float *uv1, const float *uv2,
                                   const float *uv3, const int32_t *triangles);
OB_FBX_API int32_t ob_fbx_add_node(void *handle, const char *name, int32_t parent, int32_t mesh, const float *matrix);
OB_FBX_API int32_t ob_fbx_write(void *handle, const char *path, int32_t binary);
#ifdef __cplusplus
}
#endif
