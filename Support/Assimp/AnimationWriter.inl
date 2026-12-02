// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
// Included by Bridge.cpp. Objects stay privately owned until seal() succeeds.
namespace {
template <typename T> int32_t appendAnimationObject(T **&array, unsigned &count, std::unique_ptr<T> value) {
    if (count >= static_cast<unsigned>(INT32_MAX)) throw std::overflow_error("Too many animation objects");
    auto next = std::make_unique<T *[]>(count + 1);
    if (count) std::copy(array, array + count, next.get());
    next[count] = value.get();
    delete[] array;
    array = next.release(); value.release();
    return static_cast<int32_t>(count++);
}
aiAnimation &writableAnimation(Scene &s, int32_t clip) {
    writable(s); return *s.animations[indexOf(clip, s.animations.size())];
}
aiMesh &writableAnimationMesh(Scene &s, int32_t mesh) {
    writable(s); return *s.meshes[indexOf(mesh, s.meshes.size())];
}
void validateAnimationKeys(int32_t count, const ObTransformKey *keys, bool rotation) {
    if (count < 0 || (count && !keys)) throw std::invalid_argument("Missing animation keys");
    double previous = -std::numeric_limits<double>::infinity();
    for (int32_t i = 0; i < count; ++i) {
        const auto &k = keys[i];
        if (!std::isfinite(k.time) || k.time <= previous || !std::isfinite(k.x) || !std::isfinite(k.y) ||
            !std::isfinite(k.z) || (rotation && !std::isfinite(k.w)))
            throw std::invalid_argument("Invalid animation key value/order");
        // The maintained FBX writer currently emits linear curves. Do not
        // accept stepped/cubic keys and silently change their interpolation.
        if (k.interpolation != aiAnimInterpolation_Linear && !(rotation && k.interpolation == aiAnimInterpolation_Spherical_Linear))
            throw std::invalid_argument("FBX writer does not yet preserve this interpolation");
        previous = k.time;
    }
}
std::unique_ptr<aiVectorKey[]> vectorAnimationKeys(int32_t count, const ObTransformKey *keys) {
    auto result = std::make_unique<aiVectorKey[]>(count);
    for (int32_t i = 0; i < count; ++i) {
        result[i] = aiVectorKey(keys[i].time, aiVector3D(keys[i].x, keys[i].y, keys[i].z));
        result[i].mInterpolation = static_cast<aiAnimInterpolation>(keys[i].interpolation);
    }
    return result;
}
std::unique_ptr<aiVector3D[]> morphAttribute(const float *values, unsigned count, const aiVector3D *base) {
    if (!values) return nullptr;
    if (!base) throw std::invalid_argument("Morph attribute is absent from base mesh");
    auto result = std::make_unique<aiVector3D[]>(count);
    for (unsigned i = 0; i < count; ++i) {
        if (!std::isfinite(values[i * 3]) || !std::isfinite(values[i * 3 + 1]) || !std::isfinite(values[i * 3 + 2]))
            throw std::invalid_argument("Invalid morph attribute");
        result[i] = aiVector3D(values[i * 3], values[i * 3 + 1], values[i * 3 + 2]);
    }
    return result;
}
} // namespace

int32_t ob_add_animation(void *h, const char *name, double duration, double rate) {
    return call([&]() {
        auto &s = scene(h); writable(s);
        if (!name || !std::isfinite(duration) || duration < 0 || !std::isfinite(rate) || rate <= 0)
            throw std::invalid_argument("Invalid animation name/timing");
        if (s.animations.size() >= INT32_MAX) throw std::overflow_error("Too many animations");
        auto a = std::make_unique<aiAnimation>();
        a->mName = name; a->mDuration = duration; a->mTicksPerSecond = rate;
        int32_t result = static_cast<int32_t>(s.animations.size());
        s.animations.push_back(std::move(a)); return result;
    });
}
int32_t ob_add_node_channel(void *h, int32_t clip, int32_t node, int32_t pre, int32_t post,
    int32_t positions, const ObTransformKey *positionKeys, int32_t rotations, const ObTransformKey *rotationKeys,
    int32_t scales, const ObTransformKey *scaleKeys) {
    return call([&]() {
        auto &s = scene(h); auto &a = writableAnimation(s, clip);
        const auto &name = s.nodes[indexOf(node, s.nodes.size())]->mName;
        animationNode(s, name); // require an unambiguous export binding
        if (pre < 0 || pre > 1 || post < 0 || post > 1 || !(positions || rotations || scales))
            throw std::invalid_argument("Invalid animation channel behavior/keys");
        for (unsigned i = 0; i < a.mNumChannels; ++i)
            if (a.mChannels[i]->mNodeName == name) throw std::invalid_argument("Duplicate node animation channel");
        validateAnimationKeys(positions, positionKeys, false);
        validateAnimationKeys(rotations, rotationKeys, true);
        validateAnimationKeys(scales, scaleKeys, false);
        auto c = std::make_unique<aiNodeAnim>();
        c->mNodeName = name; c->mPreState = static_cast<aiAnimBehaviour>(pre); c->mPostState = static_cast<aiAnimBehaviour>(post);
        c->mPositionKeys = vectorAnimationKeys(positions, positionKeys).release(); c->mNumPositionKeys = positions;
        c->mScalingKeys = vectorAnimationKeys(scales, scaleKeys).release(); c->mNumScalingKeys = scales;
        c->mRotationKeys = new aiQuatKey[rotations]; c->mNumRotationKeys = rotations;
        for (int32_t i = 0; i < rotations; ++i) {
            const auto &k = rotationKeys[i];
            aiQuaternion q(k.w, k.x, k.y, k.z);
            if ((q.w*q.w + q.x*q.x + q.y*q.y + q.z*q.z) < 1e-12f) throw std::invalid_argument("Zero animation quaternion");
            q.Normalize(); c->mRotationKeys[i] = aiQuatKey(k.time, q);
            c->mRotationKeys[i].mInterpolation = static_cast<aiAnimInterpolation>(k.interpolation);
        }
        return appendAnimationObject(a.mChannels, a.mNumChannels, std::move(c));
    });
}
int32_t ob_add_bone(void *h, int32_t mesh, int32_t node, const float *inverseBind, int32_t weights, const ObVertexWeight *vertexWeights) {
    return call([&]() {
        auto &s = scene(h); auto &m = writableAnimationMesh(s, mesh);
        const auto &name = s.nodes[indexOf(node, s.nodes.size())]->mName; animationNode(s, name);
        if (!inverseBind || weights <= 0 || !vertexWeights) throw std::invalid_argument("Missing bone bind/weights");
        for (unsigned i = 0; i < m.mNumBones; ++i)
            if (m.mBones[i]->mName == name) throw std::invalid_argument("Duplicate bone binding");
        auto b = std::make_unique<aiBone>(); b->mName = name;
        for (unsigned i = 0; i < 16; ++i) {
            if (!std::isfinite(inverseBind[i])) throw std::invalid_argument("Invalid inverse bind matrix");
            (&b->mOffsetMatrix.a1)[i] = inverseBind[i];
        }
        b->mWeights = new aiVertexWeight[weights]; b->mNumWeights = weights;
        for (int32_t i = 0; i < weights; ++i) {
            const auto &w = vertexWeights[i];
            if (w.vertex < 0 || static_cast<unsigned>(w.vertex) >= m.mNumVertices || !std::isfinite(w.weight) || w.weight < 0)
                throw std::invalid_argument("Invalid skin vertex weight");
            b->mWeights[i] = aiVertexWeight(w.vertex, w.weight);
        }
        return appendAnimationObject(m.mBones, m.mNumBones, std::move(b));
    });
}
int32_t ob_add_morph_target(void *h, int32_t mesh, const char *name, float weight, int32_t vertices,
    const float *positions, const float *normals, const float *tangents) {
    return call([&]() {
        auto &m = writableAnimationMesh(scene(h), mesh);
        if (!name || vertices < 0 || static_cast<unsigned>(vertices) != m.mNumVertices || !std::isfinite(weight))
            throw std::invalid_argument("Invalid morph target/default");
        auto target = std::make_unique<aiAnimMesh>(); target->mName = name;
        target->mNumVertices = vertices; target->mWeight = weight;
        target->mVertices = morphAttribute(positions, vertices, m.mVertices).release();
        target->mNormals = morphAttribute(normals, vertices, m.mNormals).release();
        target->mTangents = morphAttribute(tangents, vertices, m.mTangents).release();
        int32_t result = appendAnimationObject(m.mAnimMeshes, m.mNumAnimMeshes, std::move(target));
        m.mMethod = aiMorphingMethod_MORPH_RELATIVE;
        return result;
    });
}
int32_t ob_add_morph_channel(void *h, int32_t clip, int32_t mesh, int32_t keys, const double *times,
    const int32_t *offsets, int32_t values, const uint32_t *targets, const double *weights) {
    return call([&]() {
        auto &s = scene(h); auto &a = writableAnimation(s, clip); auto &m = writableAnimationMesh(s, mesh);
        if (keys <= 0 || values < 0 || !times || !offsets || (values && (!targets || !weights)) ||
            offsets[0] != 0 || offsets[keys] != values) throw std::invalid_argument("Invalid morph key buffers");
        for (const auto &other : s.meshes)
            if (other.get() != &m && other->mName == m.mName) throw std::invalid_argument("Ambiguous morph mesh name");
        for (unsigned i = 0; i < a.mNumMorphMeshChannels; ++i)
            if (a.mMorphMeshChannels[i]->mName == m.mName) throw std::invalid_argument("Duplicate morph mesh channel");
        auto c = std::make_unique<aiMeshMorphAnim>(); c->mName = m.mName;
        c->mKeys = new aiMeshMorphKey[keys]; c->mNumKeys = keys;
        for (int32_t i = 0; i < keys; ++i) {
            if (!std::isfinite(times[i]) || (i && times[i] <= times[i - 1]) || offsets[i] < 0 || offsets[i + 1] < offsets[i] || offsets[i + 1] > values)
                throw std::invalid_argument("Invalid morph time/offset order");
            auto &k = c->mKeys[i]; k.mTime = times[i]; k.mNumValuesAndWeights = offsets[i + 1] - offsets[i];
            k.mValues = new unsigned[k.mNumValuesAndWeights]; k.mWeights = new double[k.mNumValuesAndWeights];
            std::vector<unsigned> seen;
            for (unsigned j = 0; j < k.mNumValuesAndWeights; ++j) {
                int32_t index = offsets[i] + j;
                if (targets[index] >= m.mNumAnimMeshes || !std::isfinite(weights[index]) ||
                    std::find(seen.begin(), seen.end(), targets[index]) != seen.end())
                    throw std::invalid_argument("Invalid/duplicate morph target or weight");
                seen.push_back(targets[index]); k.mValues[j] = targets[index]; k.mWeights[j] = weights[index];
            }
        }
        return appendAnimationObject(a.mMorphMeshChannels, a.mNumMorphMeshChannels, std::move(c));
    });
}
