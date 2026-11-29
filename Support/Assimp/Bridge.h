// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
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
    const float *uv0, *uv1, *uv2, *uv3;
    const uint32_t *triangles;
} ObFbxMesh;
typedef struct ObFbxMaterial {
    float color[4], emission[3], metallic, roughness;
    const char *name, *texture, *normal_texture, *blend_mode;
} ObFbxMaterial;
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
OB_FBX_API void *ob_fbx_load(const char *path);
OB_FBX_API void *ob_fbx_create(void);
OB_FBX_API void ob_fbx_release(void *handle);
OB_FBX_API int32_t ob_fbx_counts(void *handle, int32_t *meshes, int32_t *materials, int32_t *nodes);
OB_FBX_API int32_t ob_fbx_settings(void *handle, ObFbxSettings *settings);
OB_FBX_API int32_t ob_fbx_mesh(void *handle, int32_t index, ObFbxMesh *mesh);
OB_FBX_API int32_t ob_fbx_material(void *handle, int32_t index, ObFbxMaterial *material);
OB_FBX_API int32_t ob_fbx_node(void *handle, int32_t index, ObFbxNode *node);
OB_FBX_API int32_t ob_fbx_texture(void *handle, const char *path, ObFbxTexture *texture);
OB_FBX_API int32_t ob_fbx_add_material(void *handle, const char *name, const float *color,
        const float *emission, float metallic, float roughness, const char *blend, const char *texture, const char *normal_texture);
OB_FBX_API int32_t ob_fbx_add_mesh(void *handle, const char *name, int32_t material, int32_t vertices,
        int32_t indices, const float *positions, const float *normals, const float *tangents,
        const float *colors, const float *uv0, const float *uv1, const float *uv2, const float *uv3,
        const int32_t *triangles);
OB_FBX_API int32_t ob_fbx_add_node(void *handle, const char *name, int32_t parent, int32_t mesh, const float *matrix);
OB_FBX_API int32_t ob_fbx_write(void *handle, const char *path, int32_t binary);
#ifdef __cplusplus
}
#endif
