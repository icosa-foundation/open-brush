// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
// Included by Bridge.cpp to share scene ownership and C exception boundaries.
namespace {
int32_t animationNode(const Scene &s, const aiString &name) {
    int32_t result = -1;
    for (size_t i = 0; i < s.nodes.size(); ++i) {
        if (s.nodes[i]->mName != name) continue;
        if (result >= 0) throw std::runtime_error("Ambiguous animation/bone node: " + std::string(name.C_Str()));
        result = static_cast<int32_t>(i);
    }
    if (result < 0) throw std::runtime_error("Missing animation/bone node: " + std::string(name.C_Str()));
    return result;
}
const aiAnimation &animation(Scene &s, int32_t clip) {
    return *s.data->mAnimations[indexOf(clip, s.data->mNumAnimations)];
}
const aiNodeAnim &nodeChannel(Scene &s, int32_t clip, int32_t channel) {
    const auto &a = animation(s, clip);
    return *a.mChannels[indexOf(channel, a.mNumChannels)];
}
const aiMesh &animationMesh(Scene &s, int32_t mesh) {
    return *s.data->mMeshes[indexOf(mesh, s.data->mNumMeshes)];
}
const aiBone &animationBone(Scene &s, int32_t mesh, int32_t bone) {
    const auto &m = animationMesh(s, mesh);
    return *m.mBones[indexOf(bone, m.mNumBones)];
}
const aiMeshMorphAnim &morphChannel(Scene &s, int32_t clip, int32_t channel) {
    const auto &a = animation(s, clip);
    return *a.mMorphMeshChannels[indexOf(channel, a.mNumMorphMeshChannels)];
}
std::vector<int32_t> morphBindings(Scene &s, const aiMeshMorphAnim &channel) {
    std::vector<int32_t> meshes;
    const std::string binding(channel.mName.C_Str());
    if (binding.empty()) throw std::runtime_error("Empty morph animation binding");
    for (unsigned i = 0; i < s.data->mNumMeshes; ++i)
        if (binding == s.data->mMeshes[i]->mName.C_Str()) meshes.push_back(static_cast<int32_t>(i));
    if (meshes.empty()) {
        for (const auto *node : s.nodes)
            for (unsigned i = 0; i < node->mNumMeshes; ++i)
                if (binding == std::string(node->mName.C_Str()) + "*" + std::to_string(i) &&
                    std::find(meshes.begin(), meshes.end(), node->mMeshes[i]) == meshes.end())
                    meshes.push_back(static_cast<int32_t>(node->mMeshes[i]));
    }
    if (meshes.empty()) throw std::runtime_error("Unresolved morph animation binding: " + binding);
    for (int32_t index : meshes) {
        const auto &mesh = *s.data->mMeshes[indexOf(index, s.data->mNumMeshes)];
        if (!mesh.mNumAnimMeshes) throw std::runtime_error("Morph animation mesh has no targets");
        for (unsigned k = 0; k < channel.mNumKeys; ++k) {
            const auto &key = channel.mKeys[k];
            if (key.mNumValuesAndWeights && (!key.mValues || !key.mWeights)) throw std::runtime_error("Missing morph key buffer");
            for (unsigned v = 0; v < key.mNumValuesAndWeights; ++v)
                if (key.mValues[v] >= mesh.mNumAnimMeshes || !std::isfinite(key.mWeights[v]))
                    throw std::runtime_error("Invalid morph target/weight binding");
        }
    }
    return meshes;
}
template <typename T> T &animationOutput(T *out) {
    if (!out) throw std::invalid_argument("Missing animation output");
    return *out;
}
} // namespace

int32_t ob_animation_count(void *h) {
    return call([&]() { return static_cast<int32_t>(scene(h).data->mNumAnimations); });
}
int32_t ob_morph_binding_count(void *h, int32_t clip, int32_t channel) {
    return call([&]() {
        auto &s = scene(h);
        return static_cast<int32_t>(morphBindings(s, morphChannel(s, clip, channel)).size());
    });
}
int32_t ob_morph_binding(void *h, int32_t clip, int32_t channel, int32_t binding) {
    return call([&]() {
        auto &s = scene(h); const auto meshes = morphBindings(s, morphChannel(s, clip, channel));
        return meshes[indexOf(binding, meshes.size())];
    });
}
int32_t ob_animation(void *h, int32_t clip, ObAnimation *out) {
    return call([&]() {
        const auto &a = animation(scene(h), clip);
        animationOutput(out) = {a.mName.C_Str(), a.mDuration, a.mTicksPerSecond,
            static_cast<int32_t>(a.mNumChannels), static_cast<int32_t>(a.mNumMorphMeshChannels),
            static_cast<int32_t>(a.mNumMeshChannels)};
        return 0;
    });
}
int32_t ob_node_channel(void *h, int32_t clip, int32_t channel, ObNodeChannel *out) {
    return call([&]() {
        auto &s = scene(h);
        const auto &c = nodeChannel(s, clip, channel);
        animationOutput(out) = {animationNode(s, c.mNodeName), static_cast<int32_t>(c.mNumPositionKeys),
            static_cast<int32_t>(c.mNumRotationKeys), static_cast<int32_t>(c.mNumScalingKeys),
            static_cast<int32_t>(c.mPreState), static_cast<int32_t>(c.mPostState)};
        return 0;
    });
}
int32_t ob_transform_key(void *h, int32_t clip, int32_t channel, int32_t kind, int32_t key, ObTransformKey *out) {
    return call([&]() {
        const auto &c = nodeChannel(scene(h), clip, channel);
        if (kind == 1) {
            const auto &k = c.mRotationKeys[indexOf(key, c.mNumRotationKeys)];
            animationOutput(out) = {k.mTime, k.mValue.x, k.mValue.y, k.mValue.z, k.mValue.w, static_cast<int32_t>(k.mInterpolation)};
        } else {
            if (kind != 0 && kind != 2) throw std::invalid_argument("Invalid transform key kind");
            const auto &k = kind == 0 ? c.mPositionKeys[indexOf(key, c.mNumPositionKeys)] : c.mScalingKeys[indexOf(key, c.mNumScalingKeys)];
            animationOutput(out) = {k.mTime, k.mValue.x, k.mValue.y, k.mValue.z, 0, static_cast<int32_t>(k.mInterpolation)};
        }
        return 0;
    });
}
int32_t ob_mesh_deformation(void *h, int32_t mesh, ObMeshDeformation *out) {
    return call([&]() {
        const auto &m = animationMesh(scene(h), mesh);
        animationOutput(out) = {m.mName.C_Str(), static_cast<int32_t>(m.mNumBones),
            static_cast<int32_t>(m.mNumAnimMeshes), static_cast<int32_t>(m.mMethod)};
        return 0;
    });
}
int32_t ob_bone(void *h, int32_t mesh, int32_t bone, ObBone *out) {
    return call([&]() {
        auto &s = scene(h);
        const auto &b = animationBone(s, mesh, bone);
        animationOutput(out) = {animationNode(s, b.mName), static_cast<int32_t>(b.mNumWeights), &b.mOffsetMatrix.a1};
        return 0;
    });
}
int32_t ob_vertex_weight(void *h, int32_t mesh, int32_t bone, int32_t weight, ObVertexWeight *out) {
    return call([&]() {
        auto &s = scene(h);
        const auto &b = animationBone(s, mesh, bone);
        const auto &w = b.mWeights[indexOf(weight, b.mNumWeights)];
        if (w.mVertexId >= animationMesh(s, mesh).mNumVertices || !std::isfinite(w.mWeight) || w.mWeight < 0)
            throw std::runtime_error("Invalid skin vertex weight");
        animationOutput(out) = {static_cast<int32_t>(w.mVertexId), w.mWeight};
        return 0;
    });
}
int32_t ob_morph_target(void *h, int32_t mesh, int32_t target, ObMorphTarget *out) {
    return call([&]() {
        const auto &m = animationMesh(scene(h), mesh);
        const auto &t = *m.mAnimMeshes[indexOf(target, m.mNumAnimMeshes)];
        if (t.mNumVertices != m.mNumVertices) throw std::runtime_error("Morph vertex count differs from base mesh");
        animationOutput(out) = {t.mName.C_Str(), static_cast<int32_t>(t.mNumVertices), t.mWeight,
            reinterpret_cast<const float *>(t.mVertices), reinterpret_cast<const float *>(t.mNormals),
            reinterpret_cast<const float *>(t.mTangents), reinterpret_cast<const float *>(t.mBitangents)};
        return 0;
    });
}
int32_t ob_morph_channel(void *h, int32_t clip, int32_t channel, ObMorphChannel *out) {
    return call([&]() {
        const auto &c = morphChannel(scene(h), clip, channel);
        animationOutput(out) = {c.mName.C_Str(), static_cast<int32_t>(c.mNumKeys)};
        return 0;
    });
}
int32_t ob_morph_key(void *h, int32_t clip, int32_t channel, int32_t key, ObMorphKey *out) {
    return call([&]() {
        const auto &c = morphChannel(scene(h), clip, channel);
        const auto &k = c.mKeys[indexOf(key, c.mNumKeys)];
        animationOutput(out) = {k.mTime, static_cast<int32_t>(k.mNumValuesAndWeights), k.mValues, k.mWeights};
        return 0;
    });
}
