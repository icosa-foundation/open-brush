// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#include "Bridge.h"
#include <assimp/config.h>
#include <assimp/material.h>
#include <assimp/postprocess.h>
#include <assimp/scene.h>
#include <algorithm>
#include <assimp/Exporter.hpp>
#include <assimp/Importer.hpp>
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
};
struct Scene {
    Assimp::Importer importer;
    std::unique_ptr<aiScene> owned;
    const aiScene *data = nullptr;
    std::vector<const aiNode *> nodes;
    std::vector<int32_t> parents;
    std::vector<std::vector<uint32_t>> triangles;
    std::vector<MaterialStrings> strings;
    std::vector<std::unique_ptr<aiMesh>> meshes;
    std::vector<std::unique_ptr<aiMaterial>> materials;
    std::vector<std::unique_ptr<aiNode>> pendingNodes;
    bool sealed = false;
};
Scene &scene(void *handle) {
    if (!handle) throw std::invalid_argument("Missing FBX scene handle");
    return *static_cast<Scene *>(handle);
}
void writable(Scene &s) {
    if (!s.owned || s.sealed) throw std::logic_error("FBX scene is not writable");
}
template <typename F>
int32_t call(F fn) {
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
template <typename F>
void *create(F fn) {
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
    if (index < 0 || static_cast<size_t>(index) >= count) throw std::out_of_range("FBX index out of range");
    return static_cast<size_t>(index);
}
std::string texturePath(const aiMaterial *m, aiTextureType type) {
    aiString path;
    return m->GetTexture(type, 0, &path) == aiReturn_SUCCESS ? path.C_Str() : "";
}
void metadata(aiScene &s) {
    s.mMetaData = aiMetadata::Alloc(7);
    s.mMetaData->Set(0, "UnitScaleFactor", 100.0);
    s.mMetaData->Set(1, "UpAxis", int32_t(1));
    s.mMetaData->Set(2, "UpAxisSign", int32_t(1));
    s.mMetaData->Set(3, "CoordAxis", int32_t(0));
    s.mMetaData->Set(4, "CoordAxisSign", int32_t(1));
    s.mMetaData->Set(5, "FrontAxis", int32_t(2));
    s.mMetaData->Set(6, "FrontAxisSign", int32_t(-1));
}
void seal(Scene &s) {
    writable(s);
    // Prepare all allocations before transferring ownership to aiScene.
    std::unique_ptr<aiMesh *[]> meshArray(new aiMesh *[s.meshes.size()] {});
    std::unique_ptr<aiMaterial *[]> materialArray(new aiMaterial *[s.materials.size()] {});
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
    for (auto &node : s.pendingNodes)
        node.release();
    s.owned->mNumMeshes = static_cast<unsigned>(s.meshes.size());
    s.owned->mMeshes = meshArray.release();
    s.owned->mNumMaterials = static_cast<unsigned>(s.materials.size());
    s.owned->mMaterials = materialArray.release();
    s.sealed = true;
}
} // namespace

int32_t ob_fbx_abi(void) {
    return 2;
}
const char *ob_fbx_error(void) {
    return lastError.c_str();
}
void *ob_fbx_load(const char *path) {
    return create([&]() -> void * {
        if (!path || !*path) throw std::invalid_argument("Missing FBX path");
        auto s = std::make_unique<Scene>();
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_PRESERVE_PIVOTS, true);
        // Open Brush imports a static reference model, including legacy files.
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_READ_ANIMATIONS, false);
        // The Unity adapter converts axes and file units explicitly. Avoid a
        // second conversion in Assimp's synthetic root-node transform.
        s->importer.SetPropertyBool(AI_CONFIG_IMPORT_FBX_IGNORE_UP_DIRECTION, true);
        s->importer.SetPropertyInteger(AI_CONFIG_PP_SBP_REMOVE, aiPrimitiveType_POINT | aiPrimitiveType_LINE);
        s->data = s->importer.ReadFile(path, aiProcess_Triangulate | aiProcess_SortByPType | aiProcess_ValidateDataStructure);
        if (!s->data) throw std::runtime_error(s->importer.GetErrorString());
        std::vector<std::pair<const aiNode *, int32_t>> stack{ { s->data->mRootNode, -1 } };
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
                if (m->mFaces[f].mNumIndices != 3) throw std::runtime_error("FBX triangulation produced a non-triangle");
                out.insert(out.end(), m->mFaces[f].mIndices, m->mFaces[f].mIndices + 3);
            }
        }
        s->strings.resize(s->data->mNumMaterials);
        for (unsigned i = 0; i < s->data->mNumMaterials; ++i) {
            const aiMaterial *m = s->data->mMaterials[i];
            auto &str = s->strings[i];
            aiString value;
            if (m->Get(AI_MATKEY_NAME, value) == aiReturn_SUCCESS) str.name = value.C_Str();
            if (m->Get("$raw.BlendMode", 0, 0, value) == aiReturn_SUCCESS) str.blend = value.C_Str();
            str.texture = texturePath(m, aiTextureType_BASE_COLOR);
            if (str.texture.empty()) str.texture = texturePath(m, aiTextureType_DIFFUSE);
            str.normal = texturePath(m, aiTextureType_NORMALS);
        }
        return s.release();
    });
}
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
void ob_fbx_release(void *handle) {
    delete static_cast<Scene *>(handle);
}
int32_t ob_fbx_counts(void *h, int32_t *meshes, int32_t *materials, int32_t *nodes) {
    return call([&]() { auto &s = scene(h); *meshes = static_cast<int32_t>(s.data->mNumMeshes); *materials = static_cast<int32_t>(s.data->mNumMaterials); *nodes = static_cast<int32_t>(s.nodes.size()); return 0; });
}
int32_t ob_fbx_settings(void *h, ObFbxSettings *settings) {
    return call([&]() {
        const auto *m = scene(h).data->mMetaData;
        *settings = { 0.01f, 0, 1, 1, 1, 2, -1 };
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
        if (m->mNumVertices > INT32_MAX || s.triangles[index].size() > INT32_MAX) throw std::length_error("FBX mesh is too large");
        *out = { static_cast<int32_t>(m->mNumVertices), static_cast<int32_t>(s.triangles[index].size()), static_cast<int32_t>(m->mMaterialIndex),
            reinterpret_cast<const float *>(m->mVertices), reinterpret_cast<const float *>(m->mNormals),
            reinterpret_cast<const float *>(m->mTangents), reinterpret_cast<const float *>(m->mBitangents), reinterpret_cast<const float *>(m->mColors[0]),
            reinterpret_cast<const float *>(m->mTextureCoords[0]), reinterpret_cast<const float *>(m->mTextureCoords[1]),
            reinterpret_cast<const float *>(m->mTextureCoords[2]), reinterpret_cast<const float *>(m->mTextureCoords[3]), s.triangles[index].data() };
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
        if (m->Get(AI_MATKEY_BASE_COLOR, color) != aiReturn_SUCCESS) m->Get(AI_MATKEY_COLOR_DIFFUSE, color);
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
        m->Get(AI_MATKEY_ROUGHNESS_FACTOR, out->roughness);
        auto &str = s.strings[index];
        out->name = str.name.c_str();
        out->texture = str.texture.c_str();
        out->normal_texture = str.normal.c_str();
        out->blend_mode = str.blend.c_str();
        return 0;
    });
}
int32_t ob_fbx_node(void *h, int32_t i, ObFbxNode *out) {
    return call([&]() { auto &s = scene(h); size_t index = indexOf(i, s.nodes.size()); const aiNode *n = s.nodes[index];
        *out = {s.parents[index], static_cast<int32_t>(n->mNumMeshes), n->mMeshes, &n->mTransformation.a1, n->mName.C_Str()}; return 0; });
}
int32_t ob_fbx_texture(void *h, const char *path, ObFbxTexture *out) {
    return call([&]() {
        const aiTexture *t = scene(h).data->GetEmbeddedTexture(path ? path : "");
        if (!t) {
            *out = {};
            return 0;
        }
        uint64_t bytes = t->mHeight ? uint64_t(t->mWidth) * t->mHeight * 4 : t->mWidth;
        if (bytes > INT32_MAX || t->mWidth > INT32_MAX || t->mHeight > INT32_MAX) throw std::length_error("FBX texture is too large");
        *out = { static_cast<int32_t>(t->mWidth), static_cast<int32_t>(t->mHeight), static_cast<int32_t>(bytes), reinterpret_cast<const uint8_t *>(t->pcData) };
        return 0;
    });
}
int32_t ob_fbx_add_material(void *h, const char *name, const float *color, const float *emission,
        float metallic, float roughness, const char *blend, const char *texture, const char *normalTexture) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        if (!color || !emission) throw std::invalid_argument("Missing material data");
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
        const float *uv0, const float *uv1, const float *uv2, const float *uv3, const int32_t *triangles) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        indexOf(material, s.materials.size());
        if (vertices <= 0 || indices <= 0 || indices % 3 || !positions || !triangles) throw std::invalid_argument("Invalid triangle mesh");
        for (int32_t i = 0; i < indices; ++i)
            if (triangles[i] < 0 || triangles[i] >= vertices) throw std::out_of_range("Triangle index out of range");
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
        const float *uvs[] = { uv0, uv1, uv2, uv3 };
        m->mTextureCoordsNames = new aiString *[AI_MAX_NUMBER_OF_TEXTURECOORDS] {};
        for (unsigned u = 0; u < 4; ++u)
            if (uvs[u]) {
                m->mTextureCoords[u] = new aiVector3D[vertices];
                m->mNumUVComponents[u] = 2;
                m->mTextureCoordsNames[u] = new aiString("uv" + std::to_string(u));
                for (int32_t i = 0; i < vertices; ++i)
                    m->mTextureCoords[u][i] = { uvs[u][i * 2], uvs[u][i * 2 + 1], 0 };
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
int32_t ob_fbx_add_node(void *h, const char *name, int32_t parent, int32_t mesh, const float *matrix) {
    return call([&]() {
        auto &s = scene(h);
        writable(s);
        indexOf(parent, s.nodes.size());
        if (mesh >= 0) indexOf(mesh, s.meshes.size());
        auto n = std::make_unique<aiNode>(name ? name : "Node");
        n->mParent = const_cast<aiNode *>(s.nodes[parent]);
        if (matrix) std::memcpy(&n->mTransformation.a1, matrix, sizeof(aiMatrix4x4));
        if (mesh >= 0) {
            n->mNumMeshes = 1;
            n->mMeshes = new unsigned[1]{ static_cast<unsigned>(mesh) };
        }
        int32_t result = static_cast<int32_t>(s.nodes.size());
        s.nodes.push_back(n.get());
        s.parents.push_back(parent);
        s.pendingNodes.push_back(std::move(n));
        return result;
    });
}
int32_t ob_fbx_write(void *h, const char *path, int32_t binary) {
    return call([&]() { auto &s = scene(h); if (!path || !*path) throw std::invalid_argument("Missing export path"); if (!s.sealed) seal(s);
        Assimp::Exporter exporter; if (exporter.Export(s.data, binary ? "fbx" : "fbxa", path) != aiReturn_SUCCESS) throw std::runtime_error(exporter.GetErrorString()); return 0; });
}

