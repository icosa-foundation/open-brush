// Copyright 2026 The Open Brush Authors. Licensed under the Apache License,
// Version 2.0.
#include "Bridge.h"
#include <algorithm>
#include <array>
#include <assimp/Exporter.hpp>
#include <assimp/GltfMaterial.h>
#include <assimp/Importer.hpp>
#include <assimp/config.h>
#include <assimp/material.h>
#include <assimp/postprocess.h>
#include <assimp/scene.h>
#include <cctype>
#include <cmath>
#include <cstring>
#include <limits>
#include <memory>
#include <stdexcept>
#include <string>
#include <vector>

static_assert(sizeof(ai_real) == sizeof(float), "The bridge requires single-precision Assimp");
static_assert(sizeof(aiVector3D) == 3 * sizeof(float), "Unexpected vector layout");
static_assert(sizeof(aiColor4D) == 4 * sizeof(float), "Unexpected color layout");
static_assert(sizeof(aiMatrix4x4) == 16 * sizeof(float), "Unexpected matrix layout");
namespace {
thread_local std::string lastError;
struct MaterialStrings {
    std::string name, texture, normal, blend;
    std::array<std::vector<std::string>, OB_MATERIAL_SLOTS> paths;
    std::array<aiTextureType, OB_MATERIAL_SLOTS> types;
    std::array<unsigned, OB_MATERIAL_SLOTS> offsets;
};
struct Scene {
    Assimp::Importer importer;
    std::string extension = ".fbx";
    std::unique_ptr<aiScene> owned;
    const aiScene *data = nullptr;
    std::vector<const aiNode *> nodes;
    std::vector<int32_t> parents;
    std::vector<std::vector<uint32_t>> triangles;
    std::vector<MaterialStrings> strings;
    std::vector<std::unique_ptr<aiMesh>> meshes;
    std::vector<std::unique_ptr<aiMaterial>> materials;
    std::vector<std::unique_ptr<aiAnimation>> animations;
    std::vector<std::unique_ptr<aiNode>> pendingNodes;
    bool sealed = false;
};
Scene &scene(void *handle) {
    if (!handle)
        throw std::invalid_argument("Missing FBX scene handle");
    return *static_cast<Scene *>(handle);
}
void writable(Scene &s) {
    if (!s.owned || s.sealed)
        throw std::logic_error("FBX scene is not writable");
}
template <typename F> int32_t call(F fn) {
    try {
        lastError.clear();
        return fn();
    } catch (const std::exception &e) {
        lastError = e.what();
        return -1;
    } catch (...) {
        lastError = "Unknown native FBX error";
        return -1;
    }
}
template <typename F> void *create(F fn) {
    try {
        lastError.clear();
        return fn();
    } catch (const std::exception &e) {
        lastError = e.what();
        return nullptr;
    } catch (...) {
        lastError = "Unknown native FBX error";
        return nullptr;
    }
}
size_t indexOf(int32_t index, size_t count) {
    if (index < 0 || static_cast<size_t>(index) >= count)
        throw std::out_of_range("FBX index out of range");
    return static_cast<size_t>(index);
}
aiTextureType slotType(int32_t slot) {
    static constexpr aiTextureType types[] = {aiTextureType_BASE_COLOR,
                                              aiTextureType_NORMALS,
                                              aiTextureType_EMISSION_COLOR,
                                              aiTextureType_METALNESS,
                                              aiTextureType_DIFFUSE_ROUGHNESS,
                                              aiTextureType_AMBIENT_OCCLUSION,
                                              aiTextureType_OPACITY,
                                              aiTextureType_SPECULAR,
                                              aiTextureType_SHININESS,
                                              aiTextureType_GLTF_METALLIC_ROUGHNESS,
                                              aiTextureType_HEIGHT,
                                              aiTextureType_CLEARCOAT,
                                              aiTextureType_CLEARCOAT,
                                              aiTextureType_CLEARCOAT,
                                              aiTextureType_SHEEN,
                                              aiTextureType_SHEEN,
                                              aiTextureType_TRANSMISSION,
                                              aiTextureType_TRANSMISSION,
                                              aiTextureType_ANISOTROPY,
                                              aiTextureType_SPECULAR};
    return types[indexOf(slot, OB_MATERIAL_SLOTS)];
}
bool khrSpecular(const aiMaterial *m) {
    float factor;
    return m->Get(AI_MATKEY_SPECULAR_FACTOR, factor) == aiReturn_SUCCESS;
}
unsigned slotOffset(const aiMaterial *m, int slot) {
    if (slot == OB_CLEARCOAT_ROUGHNESS || slot == OB_SHEEN_ROUGHNESS || slot == OB_THICKNESS ||
        (slot == OB_SPECULAR && khrSpecular(m)))
        return 1;
    if (slot == OB_CLEARCOAT_NORMAL)
        return 2;
    return 0;
}
bool layeredSlot(const aiMaterial *m, int slot) {
    return slot <= OB_HEIGHT && !(slot == OB_SPECULAR && khrSpecular(m)) || slot == OB_ANISOTROPY;
}
void readMaterialStrings(const aiMaterial *m, MaterialStrings &str) {
    aiString value;
    if (m->Get(AI_MATKEY_NAME, value) == aiReturn_SUCCESS)
        str.name = value.C_Str();
    if (m->Get("$raw.BlendMode", 0, 0, value) == aiReturn_SUCCESS)
        str.blend = value.C_Str();
    for (int slot = 0; slot < OB_MATERIAL_SLOTS; ++slot) {
        auto type = slotType(slot);
        if (!m->GetTextureCount(type)) {
            if (slot == OB_BASE_COLOR)
                type = m->GetTextureCount(aiTextureType_DIFFUSE) ? aiTextureType_DIFFUSE : aiTextureType_MAYA_BASE;
            if (slot == OB_EMISSION)
                type = aiTextureType_EMISSIVE;
            if (slot == OB_OCCLUSION)
                type = aiTextureType_LIGHTMAP;
            if (slot == OB_SPECULAR && !khrSpecular(m))
                type = aiTextureType_MAYA_SPECULAR_COLOR;
            if (slot == OB_ROUGHNESS)
                type = aiTextureType_MAYA_SPECULAR_ROUGHNESS;
        }
        unsigned offset = slotOffset(m, slot), count = m->GetTextureCount(type);
        if (slot == OB_SPECULAR_WEIGHT && !khrSpecular(m))
            count = 0;
        if (!layeredSlot(m, slot))
            count = count > offset ? 1 : 0;
        str.types[slot] = type;
        str.offsets[slot] = offset;
        str.paths[slot].clear();
        str.paths[slot].resize(count);
        for (unsigned layer = 0; layer < count; layer++)
            if (m->GetTexture(type, offset + layer, &value) == aiReturn_SUCCESS)
                str.paths[slot][layer] = value.C_Str();
    }
    str.texture = str.paths[OB_BASE_COLOR].empty() ? "" : str.paths[OB_BASE_COLOR][0];
    str.normal = str.paths[OB_NORMAL].empty() ? "" : str.paths[OB_NORMAL][0];
}
void metadata(aiScene &s) {
    s.mMetaData = aiMetadata::Alloc(7);
    s.mMetaData->Set(0, "UnitScaleFactor", 100.0);
    s.mMetaData->Set(1, "UpAxis", int32_t(1));
    s.mMetaData->Set(2, "UpAxisSign", int32_t(1));
    s.mMetaData->Set(3, "CoordAxis", int32_t(0));
    // Export payloads use AxisConvention.kFbxAccordingToUnity: (-X, +Y, +Z).
    s.mMetaData->Set(4, "CoordAxisSign", int32_t(-1));
    s.mMetaData->Set(5, "FrontAxis", int32_t(2));
    s.mMetaData->Set(6, "FrontAxisSign", int32_t(-1));
}
void seal(Scene &s) {
    writable(s);
    // Prepare all allocations before transferring ownership to aiScene.
    std::unique_ptr<aiMesh *[]> meshArray(new aiMesh *[s.meshes.size()] {});
    std::unique_ptr<aiMaterial *[]> materialArray(new aiMaterial *[s.materials.size()] {});
    std::unique_ptr<aiAnimation *[]> animationArray(new aiAnimation *[s.animations.size()] {});
    std::vector<std::vector<aiNode *>> children(s.nodes.size());
    std::vector<std::unique_ptr<aiNode *[]>> childArrays(s.nodes.size());
    for (size_t i = 1; i < s.nodes.size(); ++i)
        children[s.parents[i]].push_back(const_cast<aiNode *>(s.nodes[i]));
    for (size_t i = 0; i < s.nodes.size(); ++i) {
        if (!children[i].empty()) {
            childArrays[i] = std::make_unique<aiNode *[]>(children[i].size());
            std::copy(children[i].begin(), children[i].end(), childArrays[i].get());
        }
    }
    for (size_t i = 0; i < s.nodes.size(); ++i) {
        aiNode *node = const_cast<aiNode *>(s.nodes[i]);
        node->mChildren = childArrays[i].release();
        node->mNumChildren = static_cast<unsigned>(children[i].size());
    }
    for (size_t i = 0; i < s.meshes.size(); ++i)
        meshArray[i] = s.meshes[i].release();
    for (size_t i = 0; i < s.materials.size(); ++i)
        materialArray[i] = s.materials[i].release();
    for (size_t i = 0; i < s.animations.size(); ++i)
        animationArray[i] = s.animations[i].release();
    for (auto &node : s.pendingNodes)
        node.release();
    s.owned->mNumMeshes = static_cast<unsigned>(s.meshes.size());
    s.owned->mMeshes = meshArray.release();
    s.owned->mNumMaterials = static_cast<unsigned>(s.materials.size());
    s.owned->mMaterials = materialArray.release();
    s.owned->mNumAnimations = static_cast<unsigned>(s.animations.size());
    s.owned->mAnimations = animationArray.release();
    s.sealed = true;
}
} // namespace

int32_t ob_fbx_abi(void) { return 10; }
const char *ob_fbx_error(void) { return lastError.c_str(); }
int32_t ob_assimp_supports_extension(const char *extension) {
    return call([&]() {
        if (!extension)
            return 0;
        std::string ext(extension);
        std::transform(ext.begin(), ext.end(), ext.begin(),
                       [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        if (ext != ".fbx" && ext != ".3ds" && ext != ".stl")
            return 0;
        Assimp::Importer importer;
        return importer.IsExtensionSupported(ext) ? 1 : 0;
    });
}
static void *loadScene(const char *path, bool animated) {
    return create([&]() -> void * {
        if (!path || !*path)
            throw std::invalid_argument("Missing FBX path");
        auto s = std::make_unique<Scene>();
        std::string filename(path);
        auto dot = filename.find_last_of('.');
        s->extension = dot == std::string::npos ? "" : filename.substr(dot);
        std::transform(s->extension.begin(), s->extension.end(), s->extension.begin(),
                       [](unsigned char c) { return static_cast<char>(std::tolower(c)); });
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_PRESERVE_PIVOTS, true);
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_READ_ANIMATIONS, animated);
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_REQUIRE_LINEAR_ANIMATION, animated);
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_REQUIRE_SUPPORTED_DEFORMATION, animated);
        // The Unity adapter converts axes and file units explicitly. Avoid a
        // second conversion in Assimp's synthetic root-node transform.
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_IGNORE_UP_DIRECTION, true);
        s->importer.SetPropertyInteger(AI_CONFIG_PP_SBP_REMOVE, aiPrimitiveType_POINT | aiPrimitiveType_LINE);
        s->data =
            s->importer.ReadFile(path, aiProcess_Triangulate | aiProcess_SortByPType | aiProcess_ValidateDataStructure);
        if (!s->data)
            throw std::runtime_error(s->importer.GetErrorString());
        std::vector<std::pair<const aiNode *, int32_t>> stack{{s->data->mRootNode, -1}};
        while (!stack.empty()) {
            auto entry = stack.back();
            stack.pop_back();
            int32_t parent = static_cast<int32_t>(s->nodes.size());
            s->nodes.push_back(entry.first);
            s->parents.push_back(entry.second);
            for (unsigned i = entry.first->mNumChildren; i > 0; --i)
                stack.emplace_back(entry.first->mChildren[i - 1], parent);
        }
        s->triangles.resize(s->data->mNumMeshes);
        for (unsigned i = 0; i < s->data->mNumMeshes; ++i) {
            const aiMesh *m = s->data->mMeshes[i];
            auto &out = s->triangles[i];
            out.reserve(static_cast<size_t>(m->mNumFaces) * 3);
            for (unsigned f = 0; f < m->mNumFaces; ++f) {
                if (m->mFaces[f].mNumIndices != 3)
                    throw std::runtime_error("FBX triangulation produced a non-triangle");
                out.insert(out.end(), m->mFaces[f].mIndices, m->mFaces[f].mIndices + 3);
            }
        }
        s->strings.resize(s->data->mNumMaterials);
        for (unsigned i = 0; i < s->data->mNumMaterials; ++i) {
            readMaterialStrings(s->data->mMaterials[i], s->strings[i]);
        }
        return s.release();
    });
}
void *ob_fbx_load(const char *path) { return loadScene(path, false); }
void *ob_fbx_load_animated(const char *path) { return loadScene(path, true); }
void *ob_fbx_create(void) {
    return create([]() -> void * {
        auto s = std::make_unique<Scene>();
        s->owned = std::make_unique<aiScene>();
        s->owned->mRootNode = new aiNode("Root");
        metadata(*s->owned);
        s->data = s->owned.get();
        s->nodes.push_back(s->owned->mRootNode);
        s->parents.push_back(-1);
        return s.release();
    });
}
void ob_fbx_release(void *handle) { delete static_cast<Scene *>(handle); }
int32_t ob_fbx_counts(void *h, int32_t *meshes, int32_t *materials, int32_t *nodes) {
    return call([&]() {
        auto &s = scene(h);
        *meshes = static_cast<int32_t>(s.data->mNumMeshes);
        *materials = static_cast<int32_t>(s.data->mNumMaterials);
        *nodes = static_cast<int32_t>(s.nodes.size());
        return 0;
    });
}
int32_t ob_fbx_settings(void *h, ObFbxSettings *settings) {
    return call([&]() {
        const auto &s = scene(h);
        // STL has no unit or axis declarations. Use the printing convention.
        // 3DS has already baked its master scale and Z-up conversion into its root.
        if (s.extension == ".stl") {
            *settings = {0.001f, 0, 1, 2, 1, 1, 1};
            return 0;
        }
        if (s.extension != ".fbx") {
            *settings = {1.0f, 0, 1, 1, 1, 2, -1};
            return 0;
        }
        const auto *m = s.data->mMetaData;
        *settings = {0.01f, 0, 1, 1, 1, 2, -1};
        if (m) {
            double units = 1;
            float unitsFloat = 1;
            if (m->Get("UnitScaleFactor", units))
                settings->unit_meters = static_cast<float>(units * 0.01);
            else if (m->Get("UnitScaleFactor", unitsFloat))
                settings->unit_meters = unitsFloat * 0.01f;
            m->Get("CoordAxis", settings->right_axis);
            m->Get("CoordAxisSign", settings->right_sign);
            m->Get("UpAxis", settings->up_axis);
            m->Get("UpAxisSign", settings->up_sign);
            m->Get("FrontAxis", settings->front_axis);
            m->Get("FrontAxisSign", settings->front_sign);
        }
        return 0;
    });
}
int32_t ob_fbx_mesh(void *h, int32_t i, ObFbxMesh *out) {
    return call([&]() {
        auto &s = scene(h);
        size_t index = indexOf(i, s.data->mNumMeshes);
        const aiMesh *m = s.data->mMeshes[index];
        if (m->mNumVertices > INT32_MAX || s.triangles[index].size() > INT32_MAX)
            throw std::length_error("FBX mesh is too large");
        *out = {static_cast<int32_t>(m->mNumVertices),
                static_cast<int32_t>(s.triangles[index].size()),
                static_cast<int32_t>(m->mMaterialIndex),
                reinterpret_cast<const float *>(m->mVertices),
                reinterpret_cast<const float *>(m->mNormals),
                reinterpret_cast<const float *>(m->mTangents),
                reinterpret_cast<const float *>(m->mBitangents),
                reinterpret_cast<const float *>(m->mColors[0]),
                reinterpret_cast<const float *>(m->mTextureCoords[0]),
                reinterpret_cast<const float *>(m->mTextureCoords[1]),
                reinterpret_cast<const float *>(m->mTextureCoords[2]),
                reinterpret_cast<const float *>(m->mTextureCoords[3]),
                reinterpret_cast<const float *>(m->mTextureCoords[4]),
                reinterpret_cast<const float *>(m->mTextureCoords[5]),
                reinterpret_cast<const float *>(m->mTextureCoords[6]),
                reinterpret_cast<const float *>(m->mTextureCoords[7]),
                s.triangles[index].data()};
        return 0;
    });
}
int32_t ob_fbx_material(void *h, int32_t i, ObFbxMaterial *out) {
    return call([&]() {
        auto &s = scene(h);
        size_t index = indexOf(i, s.data->mNumMaterials);
        const aiMaterial *m = s.data->mMaterials[index];
        *out = {};
        aiColor4D color(1, 1, 1, 1);
        aiColor3D emission(0, 0, 0);
        if (m->Get(AI_MATKEY_BASE_COLOR, color) != aiReturn_SUCCESS)
            m->Get(AI_MATKEY_COLOR_DIFFUSE, color);
        m->Get(AI_MATKEY_OPACITY, color.a);
        m->Get(AI_MATKEY_COLOR_EMISSIVE, emission);
        float emissionIntensity = 1;
        m->Get(AI_MATKEY_EMISSIVE_INTENSITY, emissionIntensity);
        emission.r *= emissionIntensity;
        emission.g *= emissionIntensity;
        emission.b *= emissionIntensity;
        std::copy_n(&color.r, 4, out->color);
        std::copy_n(&emission.r, 3, out->emission);
        out->metallic = 0;
        out->roughness = 1;
        m->Get(AI_MATKEY_METALLIC_FACTOR, out->metallic);
        out->shininess = 0;
        m->Get(AI_MATKEY_SHININESS, out->shininess);
        if (m->Get(AI_MATKEY_ROUGHNESS_FACTOR, out->roughness) != aiReturn_SUCCESS &&
            !m->GetTextureCount(aiTextureType_DIFFUSE_ROUGHNESS) &&
            !m->GetTextureCount(aiTextureType_GLTF_METALLIC_ROUGHNESS))
            out->roughness = std::sqrt(2.0f / (std::max(0.0f, out->shininess) + 2.0f));
        aiColor3D specular(0, 0, 0);
        if (m->Get(AI_MATKEY_COLOR_SPECULAR, specular) == aiReturn_SUCCESS)
            out->properties |= 1;
        else if (m->GetTextureCount(aiTextureType_SPECULAR))
            specular = aiColor3D(1, 1, 1);
        float propertyValue;
        if (m->Get(AI_MATKEY_METALLIC_FACTOR, propertyValue) == aiReturn_SUCCESS)
            out->properties |= 2;
        if (m->Get(AI_MATKEY_ROUGHNESS_FACTOR, propertyValue) == aiReturn_SUCCESS)
            out->properties |= 4;
        if (m->Get(AI_MATKEY_SHININESS, propertyValue) == aiReturn_SUCCESS)
            out->properties |= 8;
        out->bump_scale = 1;
        m->Get(AI_MATKEY_BUMPSCALING, out->bump_scale);
        out->specular_strength = 1;
        m->Get(AI_MATKEY_SHININESS_STRENGTH, out->specular_strength);
        std::copy_n(&specular.r, 3, out->specular);
        m->Get(AI_MATKEY_TWOSIDED, out->two_sided);
        out->normal_scale = out->occlusion_strength = 1;
        m->Get(AI_MATKEY_GLTF_TEXTURE_SCALE(aiTextureType_NORMALS, 0), out->normal_scale);
        m->Get(AI_MATKEY_GLTF_TEXTURE_STRENGTH(aiTextureType_LIGHTMAP, 0), out->occlusion_strength);
        out->alpha_cutoff = 0.5f;
        m->Get(AI_MATKEY_GLTF_ALPHACUTOFF, out->alpha_cutoff);
        aiString alphaMode;
        out->alpha_mode = -1; // No declared mode: infer from opacity and maps.
        if (m->Get(AI_MATKEY_GLTF_ALPHAMODE, alphaMode) == aiReturn_SUCCESS)
            out->alpha_mode = alphaMode == aiString("MASK") ? 1 : alphaMode == aiString("BLEND") ? 2 : 0;
        auto &str = s.strings[index];
        out->name = str.name.c_str();
        out->texture = str.texture.c_str();
        out->normal_texture = str.normal.c_str();
        out->blend_mode = str.blend.c_str();
        return 0;
    });
}
int32_t ob_fbx_material_texture(void *h, int32_t material, int32_t slot, ObMaterialTexture *out) {
    return ob_material_texture_layer(h, material, slot, 0, out);
}
int32_t ob_material_texture_layer(void *h, int32_t material, int32_t slot, int32_t layer, ObMaterialTexture *out) {
    return call([&]() {
        auto &s = scene(h);
        auto index = indexOf(material, s.data->mNumMaterials);
        auto slotIndex = indexOf(slot, OB_MATERIAL_SLOTS);
        const auto &str = s.strings[index];
        *out = {};
        if (layer < 0)
            throw std::out_of_range("Negative texture layer");
        if (static_cast<size_t>(layer) >= str.paths[slotIndex].size())
            return 0;
        if (str.paths[slotIndex][layer].empty())
            return 0;
        const auto *m = s.data->mMaterials[index];
        const auto type = str.types[slotIndex];
        unsigned textureIndex = str.offsets[indexOf(slot, OB_MATERIAL_SLOTS)] + static_cast<unsigned>(layer);
        aiString path;
        unsigned uv = 0;
        aiTextureMapping mapping = aiTextureMapping_UV;
        aiTextureMapMode wrap[3] = {aiTextureMapMode_Wrap, aiTextureMapMode_Wrap, aiTextureMapMode_Wrap};
        aiTextureOp operation = aiTextureOp_Multiply;
        m->GetTexture(type, textureIndex, &path, &mapping, &uv, nullptr, &operation, wrap);
        out->operation = operation;
        out->layers = static_cast<int32_t>(str.paths[indexOf(slot, OB_MATERIAL_SLOTS)].size());
        out->path = str.paths[slotIndex][layer].c_str();
        out->uv_channel = static_cast<int32_t>(uv);
        out->mapping = mapping;
        out->wrap_u = wrap[0];
        out->wrap_v = wrap[1];
        aiUVTransform transform;
        m->Get(AI_MATKEY_UVTRANSFORM(type, textureIndex), transform);
        out->offset[0] = transform.mTranslation.x;
        out->offset[1] = transform.mTranslation.y;
        out->scale[0] = transform.mScaling.x;
        out->scale[1] = transform.mScaling.y;
        out->rotation = transform.mRotation;
        out->strength = 1;
        m->Get(AI_MATKEY_TEXBLEND(type, textureIndex), out->strength);
        m->Get(AI_MATKEY_TEXFLAGS(type, textureIndex), out->flags);
        aiVector3D axis(0, 1, 0);
        m->Get(AI_MATKEY_TEXMAP_AXIS(type, textureIndex), axis);
        std::copy_n(&axis.x, 3, out->axis);
        return 1;
    });
}
int32_t ob_fbx_set_material_texture(void *h, int32_t material, int32_t slot, const ObMaterialTexture *in) {
    return ob_set_material_texture_layer(h, material, slot, 0, in);
}
int32_t ob_set_material_texture_layer(void *h, int32_t material, int32_t slot, int32_t layer,
                                      const ObMaterialTexture *in) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        auto *m = s.materials[indexOf(material, s.materials.size())].get();
        if (layer < 0)
            throw std::out_of_range("Negative texture layer");
        if (!layeredSlot(m, slot) && layer != 0)
            throw std::out_of_range("This parameter has a dedicated texture index");
        unsigned textureIndex = slotOffset(m, slot) + static_cast<unsigned>(layer);
        auto type = slotType(slot);
        // The FBX writer consumes the legacy texture keys.
        if (slot == OB_BASE_COLOR)
            type = aiTextureType_DIFFUSE;
        if (slot == OB_EMISSION)
            type = aiTextureType_EMISSIVE;
        if (slot == OB_OCCLUSION)
            type = aiTextureType_LIGHTMAP;
        aiString path(in->path ? in->path : "");
        m->AddProperty(&path, AI_MATKEY_TEXTURE(type, textureIndex));
        m->AddProperty(&in->uv_channel, 1, AI_MATKEY_UVWSRC(type, textureIndex));
        m->AddProperty(&in->wrap_u, 1, AI_MATKEY_MAPPINGMODE_U(type, textureIndex));
        m->AddProperty(&in->wrap_v, 1, AI_MATKEY_MAPPINGMODE_V(type, textureIndex));
        aiUVTransform transform;
        transform.mTranslation = aiVector2D(in->offset[0], in->offset[1]);
        transform.mScaling = aiVector2D(in->scale[0], in->scale[1]);
        transform.mRotation = in->rotation;
        m->AddProperty(&transform, 1, AI_MATKEY_UVTRANSFORM(type, textureIndex));
        m->AddProperty(&in->flags, 1, AI_MATKEY_TEXFLAGS(type, textureIndex));
        m->AddProperty(&in->mapping, 1, AI_MATKEY_MAPPING(type, textureIndex));
        m->AddProperty(&in->strength, 1, AI_MATKEY_TEXBLEND(type, textureIndex));
        m->AddProperty(&in->operation, 1, AI_MATKEY_TEXOP(type, textureIndex));
        aiVector3D axis(in->axis[0], in->axis[1], in->axis[2]);
        m->AddProperty(&axis, 1, AI_MATKEY_TEXMAP_AXIS(type, textureIndex));
        return 0;
    });
}
int32_t ob_material_extensions(void *h, int32_t material, ObMaterialExtensions *out) {
    return call([&]() {
        auto &s = scene(h);
        const auto *m = s.data->mMaterials[indexOf(material, s.data->mNumMaterials)];
        *out = {};
        out->clearcoat_normal_scale = 1;
        out->sheen_roughness = 1;
        out->attenuation[0] = out->attenuation[1] = out->attenuation[2] = 1;
        out->attenuation_distance = std::numeric_limits<float>::infinity();
        out->ior = 1.5f;
        out->specular_weight = 1;
        m->Get(AI_MATKEY_CLEARCOAT_FACTOR, out->clearcoat);
        m->Get(AI_MATKEY_CLEARCOAT_ROUGHNESS_FACTOR, out->clearcoat_roughness);
        m->Get(AI_MATKEY_GLTF_TEXTURE_SCALE(aiTextureType_CLEARCOAT, 2), out->clearcoat_normal_scale);
        aiColor3D sheen(0, 0, 0), attenuation(1, 1, 1);
        m->Get(AI_MATKEY_SHEEN_COLOR_FACTOR, sheen);
        std::copy_n(&sheen.r, 3, out->sheen);
        m->Get(AI_MATKEY_SHEEN_ROUGHNESS_FACTOR, out->sheen_roughness);
        m->Get(AI_MATKEY_TRANSMISSION_FACTOR, out->transmission);
        m->Get(AI_MATKEY_VOLUME_THICKNESS_FACTOR, out->thickness);
        m->Get(AI_MATKEY_VOLUME_ATTENUATION_COLOR, attenuation);
        std::copy_n(&attenuation.r, 3, out->attenuation);
        m->Get(AI_MATKEY_VOLUME_ATTENUATION_DISTANCE, out->attenuation_distance);
        if (m->Get(AI_MATKEY_REFRACTI, out->ior) == aiReturn_SUCCESS)
            out->flags |= 1;
        m->Get(AI_MATKEY_ANISOTROPY_FACTOR, out->anisotropy);
        m->Get(AI_MATKEY_ANISOTROPY_ROTATION, out->anisotropy_rotation);
        if (m->Get(AI_MATKEY_SPECULAR_FACTOR, out->specular_weight) == aiReturn_SUCCESS)
            out->flags |= 2;
        int shading = aiShadingMode_Phong;
        m->Get(AI_MATKEY_SHADING_MODEL, shading);
        if (shading == aiShadingMode_NoShading)
            out->flags |= 4;
        return 0;
    });
}
int32_t ob_set_material_extensions(void *h, int32_t material, const ObMaterialExtensions *in) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        auto *m = s.materials[indexOf(material, s.materials.size())].get();
        m->AddProperty(&in->clearcoat, 1, AI_MATKEY_CLEARCOAT_FACTOR);
        m->AddProperty(&in->clearcoat_roughness, 1, AI_MATKEY_CLEARCOAT_ROUGHNESS_FACTOR);
        m->AddProperty(&in->clearcoat_normal_scale, 1, AI_MATKEY_GLTF_TEXTURE_SCALE(aiTextureType_CLEARCOAT, 2));
        aiColor3D sheen(in->sheen[0], in->sheen[1], in->sheen[2]),
            attenuation(in->attenuation[0], in->attenuation[1], in->attenuation[2]);
        m->AddProperty(&sheen, 1, AI_MATKEY_SHEEN_COLOR_FACTOR);
        m->AddProperty(&in->sheen_roughness, 1, AI_MATKEY_SHEEN_ROUGHNESS_FACTOR);
        m->AddProperty(&in->transmission, 1, AI_MATKEY_TRANSMISSION_FACTOR);
        m->AddProperty(&in->thickness, 1, AI_MATKEY_VOLUME_THICKNESS_FACTOR);
        m->AddProperty(&attenuation, 1, AI_MATKEY_VOLUME_ATTENUATION_COLOR);
        m->AddProperty(&in->attenuation_distance, 1, AI_MATKEY_VOLUME_ATTENUATION_DISTANCE);
        m->AddProperty(&in->anisotropy, 1, AI_MATKEY_ANISOTROPY_FACTOR);
        m->AddProperty(&in->anisotropy_rotation, 1, AI_MATKEY_ANISOTROPY_ROTATION);
        if (in->flags & 1)
            m->AddProperty(&in->ior, 1, AI_MATKEY_REFRACTI);
        if (in->flags & 2)
            m->AddProperty(&in->specular_weight, 1, AI_MATKEY_SPECULAR_FACTOR);
        if (in->flags & 4) {
            int shading = aiShadingMode_NoShading;
            m->AddProperty(&shading, 1, AI_MATKEY_SHADING_MODEL);
        }
        return 0;
    });
}
int32_t ob_fbx_set_material_details(void *h, int32_t material, const ObFbxMaterial *in) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        auto *m = s.materials[indexOf(material, s.materials.size())].get();
        aiColor3D specular(in->specular[0], in->specular[1], in->specular[2]);
        m->AddProperty(&specular, 1, AI_MATKEY_COLOR_SPECULAR);
        m->AddProperty(&in->shininess, 1, AI_MATKEY_SHININESS);
        m->AddProperty(&in->specular_strength, 1, AI_MATKEY_SHININESS_STRENGTH);
        m->AddProperty(&in->bump_scale, 1, AI_MATKEY_BUMPSCALING);
        m->AddProperty(&in->two_sided, 1, AI_MATKEY_TWOSIDED);
        m->AddProperty(&in->normal_scale, 1, AI_MATKEY_GLTF_TEXTURE_SCALE(aiTextureType_NORMALS, 0));
        m->AddProperty(&in->occlusion_strength, 1, AI_MATKEY_GLTF_TEXTURE_STRENGTH(aiTextureType_LIGHTMAP, 0));
        if (in->alpha_mode >= 0) {
            aiString alphaMode(in->alpha_mode == 1 ? "MASK" : in->alpha_mode == 2 ? "BLEND" : "OPAQUE");
            m->AddProperty(&alphaMode, AI_MATKEY_GLTF_ALPHAMODE);
            m->AddProperty(&in->alpha_cutoff, 1, AI_MATKEY_GLTF_ALPHACUTOFF);
        }
        return 0;
    });
}
int32_t ob_fbx_node(void *h, int32_t i, ObFbxNode *out) {
    return call([&]() {
        auto &s = scene(h);
        size_t index = indexOf(i, s.nodes.size());
        const aiNode *n = s.nodes[index];
        *out = {s.parents[index], static_cast<int32_t>(n->mNumMeshes), n->mMeshes, &n->mTransformation.a1,
                n->mName.C_Str()};
        return 0;
    });
}
int32_t ob_fbx_texture(void *h, const char *path, ObFbxTexture *out) {
    return call([&]() {
        const aiTexture *t = scene(h).data->GetEmbeddedTexture(path ? path : "");
        if (!t) {
            *out = {};
            return 0;
        }
        uint64_t bytes = t->mHeight ? uint64_t(t->mWidth) * t->mHeight * 4 : t->mWidth;
        if (bytes > INT32_MAX || t->mWidth > INT32_MAX || t->mHeight > INT32_MAX)
            throw std::length_error("FBX texture is too large");
        *out = {static_cast<int32_t>(t->mWidth), static_cast<int32_t>(t->mHeight), static_cast<int32_t>(bytes),
                reinterpret_cast<const uint8_t *>(t->pcData)};
        return 0;
    });
}
int32_t ob_fbx_add_material(void *h, const char *name, const float *color, const float *emission, float metallic,
                            float roughness, const char *blend, const char *texture, const char *normalTexture) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        if (!color || !emission)
            throw std::invalid_argument("Missing material data");
        auto m = std::make_unique<aiMaterial>();
        aiString n(name ? name : "Material");
        m->AddProperty(&n, AI_MATKEY_NAME);
        aiColor3D c(color[0], color[1], color[2]), e(emission[0], emission[1], emission[2]);
        m->AddProperty(&c, 1, AI_MATKEY_COLOR_DIFFUSE);
        m->AddProperty(&e, 1, AI_MATKEY_COLOR_EMISSIVE);
        m->AddProperty(color + 3, 1, AI_MATKEY_OPACITY);
        m->AddProperty(&metallic, 1, AI_MATKEY_METALLIC_FACTOR);
        m->AddProperty(&roughness, 1, AI_MATKEY_ROUGHNESS_FACTOR);
        int shading = aiShadingMode_Phong;
        m->AddProperty(&shading, 1, AI_MATKEY_SHADING_MODEL);
        if (blend && *blend) {
            aiString value(blend);
            m->AddProperty(&value, "$raw.BlendMode", 0, 0);
        }
        if (texture && *texture) {
            aiString value(texture);
            m->AddProperty(&value, AI_MATKEY_TEXTURE_DIFFUSE(0));
        }
        if (normalTexture && *normalTexture) {
            aiString value(normalTexture);
            m->AddProperty(&value, AI_MATKEY_TEXTURE_NORMALS(0));
        }
        int32_t result = static_cast<int32_t>(s.materials.size());
        s.materials.push_back(std::move(m));
        return result;
    });
}
int32_t ob_fbx_add_mesh(void *h, const char *name, int32_t material, int32_t vertices, int32_t indices,
                        const float *positions, const float *normals, const float *tangents, const float *colors,
                        const float *uv0, const float *uv1, const float *uv2, const float *uv3,
                        const int32_t *triangles) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        indexOf(material, s.materials.size());
        if (vertices <= 0 || indices <= 0 || indices % 3 || !positions || !triangles)
            throw std::invalid_argument("Invalid triangle mesh");
        for (int32_t i = 0; i < indices; ++i)
            if (triangles[i] < 0 || triangles[i] >= vertices)
                throw std::out_of_range("Triangle index out of range");
        auto m = std::make_unique<aiMesh>();
        m->mName = aiString(name ? name : "Mesh");
        m->mMaterialIndex = static_cast<unsigned>(material);
        m->mPrimitiveTypes = aiPrimitiveType_TRIANGLE;
        m->mNumVertices = static_cast<unsigned>(vertices);
        m->mVertices = new aiVector3D[vertices];
        std::memcpy(m->mVertices, positions, sizeof(aiVector3D) * size_t(vertices));
        if (normals) {
            m->mNormals = new aiVector3D[vertices];
            std::memcpy(m->mNormals, normals, sizeof(aiVector3D) * size_t(vertices));
        }
        if (colors) {
            m->mColors[0] = new aiColor4D[vertices];
            std::memcpy(m->mColors[0], colors, sizeof(aiColor4D) * size_t(vertices));
        }
        if (tangents && normals) {
            m->mTangents = new aiVector3D[vertices];
            m->mBitangents = new aiVector3D[vertices];
            for (int32_t i = 0; i < vertices; ++i) {
                aiVector3D t(tangents[i * 4], tangents[i * 4 + 1], tangents[i * 4 + 2]);
                m->mTangents[i] = t;
                m->mBitangents[i] = (m->mNormals[i] ^ t) * tangents[i * 4 + 3];
            }
        }
        const float *uvs[] = {uv0, uv1, uv2, uv3};
        m->mTextureCoordsNames = new aiString *[AI_MAX_NUMBER_OF_TEXTURECOORDS] {};
        for (unsigned u = 0; u < 4; ++u)
            if (uvs[u]) {
                m->mTextureCoords[u] = new aiVector3D[vertices];
                m->mNumUVComponents[u] = 2;
                m->mTextureCoordsNames[u] = new aiString("uv" + std::to_string(u));
                for (int32_t i = 0; i < vertices; ++i)
                    m->mTextureCoords[u][i] = {uvs[u][i * 2], uvs[u][i * 2 + 1], 0};
            }
        m->mNumFaces = static_cast<unsigned>(indices / 3);
        m->mFaces = new aiFace[m->mNumFaces];
        for (unsigned f = 0; f < m->mNumFaces; ++f) {
            m->mFaces[f].mNumIndices = 3;
            m->mFaces[f].mIndices = new unsigned[3];
            for (unsigned k = 0; k < 3; ++k)
                m->mFaces[f].mIndices[k] = static_cast<unsigned>(triangles[f * 3 + k]);
        }
        int32_t result = static_cast<int32_t>(s.meshes.size());
        s.meshes.push_back(std::move(m));
        return result;
    });
}
int32_t ob_set_mesh_uv(void *h, int32_t mesh, int32_t channel, int32_t vertices, const float *uv) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        auto *m = s.meshes[indexOf(mesh, s.meshes.size())].get();
        indexOf(channel, AI_MAX_NUMBER_OF_TEXTURECOORDS);
        if (!uv || vertices != static_cast<int32_t>(m->mNumVertices))
            throw std::invalid_argument("UV vertex count mismatch");
        auto data = std::make_unique<aiVector3D[]>(m->mNumVertices);
        for (unsigned i = 0; i < m->mNumVertices; ++i)
            data[i] = aiVector3D(uv[i * 2], uv[i * 2 + 1], 0);
        delete[] m->mTextureCoords[channel];
        m->mTextureCoords[channel] = data.release();
        m->mNumUVComponents[channel] = 2;
        return 0;
    });
}
int32_t ob_fbx_add_node(void *h, const char *name, int32_t parent, int32_t mesh, const float *matrix) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        indexOf(parent, s.nodes.size());
        if (mesh >= 0)
            indexOf(mesh, s.meshes.size());
        auto n = std::make_unique<aiNode>(name ? name : "Node");
        n->mParent = const_cast<aiNode *>(s.nodes[parent]);
        if (matrix)
            std::memcpy(&n->mTransformation.a1, matrix, sizeof(aiMatrix4x4));
        if (mesh >= 0) {
            n->mNumMeshes = 1;
            n->mMeshes = new unsigned[1]{static_cast<unsigned>(mesh)};
        }
        int32_t result = static_cast<int32_t>(s.nodes.size());
        s.nodes.push_back(n.get());
        s.parents.push_back(parent);
        s.pendingNodes.push_back(std::move(n));
        return result;
    });
}
int32_t ob_fbx_write(void *h, const char *path, int32_t binary) {
    return call([&]() {
        auto &s = scene(h);
        if (!path || !*path)
            throw std::invalid_argument("Missing export path");
        if (!s.sealed)
            seal(s);
        Assimp::Exporter exporter;
        if (exporter.Export(s.data, binary ? "fbx" : "fbxa", path) != aiReturn_SUCCESS)
            throw std::runtime_error(exporter.GetErrorString());
        return 0;
    });
}
#include "AnimationBridge.inl"
#include "AnimationWriter.inl"
