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
// Animated loading is opt-in until the runtime Unity builder adopts this API.
OB_FBX_API void *ob_fbx_load_animated(const char *path);

// ABI 8: all pointers are borrowed, read-only, and valid until scene release.
// Times/durations are in source ticks. A zero tick rate means unspecified.
// Node/mesh/target indices refer to the same scene's indexed static data.
typedef struct ObAnimation {
    const char *name;
    double duration, ticks_per_second;
    int32_t node_channels, morph_channels, mesh_channels;
} ObAnimation;
typedef struct ObNodeChannel {
    int32_t node, positions, rotations, scales, pre_state, post_state;
} ObNodeChannel;
typedef struct ObTransformKey {
    double time;
    float x, y, z, w; // rotation is xyzw; vector keys use xyz
    int32_t interpolation; // Assimp interpolation enum; not a Unity tangent mode
} ObTransformKey;
typedef struct ObMeshDeformation {
    const char *name;
    int32_t bones, targets, method;
} ObMeshDeformation;
typedef struct ObBone {
    int32_t node, weights;
    const float *inverse_bind; // row-major 4x4 in source coordinates
} ObBone;
typedef struct ObVertexWeight {
    int32_t vertex;
    float weight;
} ObVertexWeight;
typedef struct ObMorphTarget {
    const char *name;
    int32_t vertices;
    float weight;
    // Absolute replacement attributes, not deltas. Null means use base mesh.
    const float *positions, *normals, *tangents, *bitangents;
} ObMorphTarget;
typedef struct ObMorphChannel {
    const char *mesh_name; // may select several material-split meshes
    int32_t keys;
} ObMorphChannel;
typedef struct ObMorphKey {
    double time;
    int32_t count;
    const uint32_t *targets;
    const double *weights;
} ObMorphKey;
OB_FBX_API int32_t ob_animation_count(void *handle);
OB_FBX_API int32_t ob_animation(void *handle, int32_t clip, ObAnimation *out);
OB_FBX_API int32_t ob_node_channel(void *handle, int32_t clip, int32_t channel, ObNodeChannel *out);
// kind: 0 translation, 1 rotation, 2 scale.
OB_FBX_API int32_t ob_transform_key(void *handle, int32_t clip, int32_t channel, int32_t kind, int32_t key, ObTransformKey *out);
OB_FBX_API int32_t ob_mesh_deformation(void *handle, int32_t mesh, ObMeshDeformation *out);
OB_FBX_API int32_t ob_bone(void *handle, int32_t mesh, int32_t bone, ObBone *out);
OB_FBX_API int32_t ob_vertex_weight(void *handle, int32_t mesh, int32_t bone, int32_t weight, ObVertexWeight *out);
OB_FBX_API int32_t ob_morph_target(void *handle, int32_t mesh, int32_t target, ObMorphTarget *out);
OB_FBX_API int32_t ob_morph_channel(void *handle, int32_t clip, int32_t channel, ObMorphChannel *out);
OB_FBX_API int32_t ob_morph_key(void *handle, int32_t clip, int32_t channel, int32_t key, ObMorphKey *out);
// ABI 10 resolves both mesh-name groups and Assimp's node-name*mesh-slot
// bindings to stable scene mesh indices. Unresolved/invalid bindings are errors.
OB_FBX_API int32_t ob_morph_binding_count(void *handle, int32_t clip, int32_t channel);
OB_FBX_API int32_t ob_morph_binding(void *handle, int32_t clip, int32_t channel, int32_t binding);
// ABI 9: write APIs copy all input buffers before returning. Animation node
// names and animated mesh names must be unique in the destination scene.
OB_FBX_API int32_t ob_add_animation(void *handle, const char *name, double duration, double ticks_per_second);
OB_FBX_API int32_t ob_add_node_channel(void *handle, int32_t clip, int32_t node, int32_t pre_state, int32_t post_state,
    int32_t positions, const ObTransformKey *position_keys, int32_t rotations, const ObTransformKey *rotation_keys,
    int32_t scales, const ObTransformKey *scale_keys);
OB_FBX_API int32_t ob_add_bone(void *handle, int32_t mesh, int32_t node, const float *inverse_bind,
    int32_t weights, const ObVertexWeight *vertex_weights);
OB_FBX_API int32_t ob_add_morph_target(void *handle, int32_t mesh, const char *name, float default_weight,
    int32_t vertices, const float *positions, const float *normals, const float *tangents);
// offsets contains keys+1 entries into flattened targets/weights, beginning at
// zero and ending at values. Times are strictly increasing source ticks.
OB_FBX_API int32_t ob_add_morph_channel(void *handle, int32_t clip, int32_t mesh, int32_t keys,
    const double *times, const int32_t *offsets, int32_t values, const uint32_t *targets, const double *weights);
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
