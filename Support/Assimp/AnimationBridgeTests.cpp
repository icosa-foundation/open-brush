// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#include "Bridge.cpp"
#include <iostream>

static void require(bool condition, const char *message) {
    if (!condition) throw std::runtime_error(message);
}
int main() {
    try {
        Scene s;
        s.owned = std::make_unique<aiScene>();
        s.data = s.owned.get();
        auto &data = *s.owned;
        data.mRootNode = new aiNode("root");
        data.mRootNode->mNumChildren = 1;
        data.mRootNode->mChildren = new aiNode *[1]{new aiNode("joint")};
        auto *joint = data.mRootNode->mChildren[0];
        joint->mParent = data.mRootNode;
        s.nodes = {data.mRootNode, joint};
        s.parents = {-1, 0};
        data.mNumMeshes = 1;
        data.mMeshes = new aiMesh *[1]{new aiMesh()};
        auto &mesh = *data.mMeshes[0];
        mesh.mName = "face";
        mesh.mNumVertices = 1;
        mesh.mVertices = new aiVector3D[1]{aiVector3D(1, 2, 3)};
        mesh.mNumBones = 1;
        mesh.mBones = new aiBone *[1]{new aiBone()};
        mesh.mBones[0]->mName = "joint";
        mesh.mBones[0]->mNumWeights = 1;
        mesh.mBones[0]->mWeights = new aiVertexWeight[1]{aiVertexWeight(0, 0.75f)};
        mesh.mNumAnimMeshes = 1;
        mesh.mAnimMeshes = new aiAnimMesh *[1]{new aiAnimMesh()};
        mesh.mAnimMeshes[0]->mName = "smile";
        mesh.mAnimMeshes[0]->mWeight = -0.25f;
        mesh.mAnimMeshes[0]->mNumVertices = 1;
        mesh.mAnimMeshes[0]->mVertices = new aiVector3D[1]{aiVector3D(4, 5, 6)};
        data.mNumAnimations = 1;
        data.mAnimations = new aiAnimation *[1]{new aiAnimation()};
        auto &a = *data.mAnimations[0];
        a.mName = "take"; a.mDuration = 48; a.mTicksPerSecond = 24;
        a.mNumChannels = 1;
        a.mChannels = new aiNodeAnim *[1]{new aiNodeAnim()};
        auto &c = *a.mChannels[0];
        c.mNodeName = "joint";
        c.mNumPositionKeys = 1;
        c.mPositionKeys = new aiVectorKey[1]{aiVectorKey(12, aiVector3D(1, 2, 3))};
        c.mPositionKeys[0].mInterpolation = aiAnimInterpolation_Step;
        c.mNumRotationKeys = 1;
        c.mRotationKeys = new aiQuatKey[1]{aiQuatKey(12, aiQuaternion(1, 0, 0, 0))};
        a.mNumMorphMeshChannels = 1;
        a.mMorphMeshChannels = new aiMeshMorphAnim *[1]{new aiMeshMorphAnim()};
        auto &m = *a.mMorphMeshChannels[0];
        m.mName = "face"; m.mNumKeys = 1; m.mKeys = new aiMeshMorphKey[1];
        m.mKeys[0].mTime = 12; m.mKeys[0].mNumValuesAndWeights = 1;
        m.mKeys[0].mValues = new unsigned[1]{0}; m.mKeys[0].mWeights = new double[1]{-0.5};

        require(ob_fbx_abi() == 8 && ob_animation_count(&s) == 1, "ABI/count mismatch");
        ObAnimation clip{};
        require(ob_animation(&s, 0, &clip) == 0 && clip.duration == 48 && clip.ticks_per_second == 24 &&
            clip.node_channels == 1 && clip.morph_channels == 1, "Clip data lost");
        ObNodeChannel channel{};
        require(ob_node_channel(&s, 0, 0, &channel) == 0 && channel.node == 1, "Node binding lost");
        ObTransformKey key{};
        require(ob_transform_key(&s, 0, 0, 0, 0, &key) == 0 && key.time == 12 && key.z == 3 &&
            key.interpolation == aiAnimInterpolation_Step, "Vector/interpolation lost");
        require(ob_transform_key(&s, 0, 0, 1, 0, &key) == 0 && key.w == 1 && key.x == 0, "Quaternion order changed");
        ObBone bone{}; ObVertexWeight weight{};
        require(ob_bone(&s, 0, 0, &bone) == 0 && bone.node == 1 && bone.inverse_bind[0] == 1, "Bind data lost");
        require(ob_vertex_weight(&s, 0, 0, 0, &weight) == 0 && weight.vertex == 0 && weight.weight == 0.75f, "Skin weight lost");
        ObMorphTarget target{}; ObMorphKey morphKey{};
        require(ob_morph_target(&s, 0, 0, &target) == 0 && target.positions[0] == 4 && target.weight == -0.25f &&
            target.normals == nullptr, "Absolute morph/default data lost");
        require(ob_morph_key(&s, 0, 0, 0, &morphKey) == 0 && morphKey.time == 12 &&
            morphKey.targets[0] == 0 && morphKey.weights[0] == -0.5, "Morph curve data lost");
        require(ob_animation(&s, -1, &clip) == -1 && ob_node_channel(&s, 0, 1, &channel) == -1 &&
            ob_transform_key(&s, 0, 0, 3, 0, &key) == -1 && ob_animation(&s, 0, nullptr) == -1,
            "Invalid request was accepted");
        data.mRootNode->mName = "joint";
        require(ob_bone(&s, 0, 0, &bone) == -1 && std::string(ob_fbx_error()).find("Ambiguous") != std::string::npos,
            "Ambiguous binding silently accepted");
        data.mRootNode->mName = "root"; c.mNodeName = "missing";
        require(ob_node_channel(&s, 0, 0, &channel) == -1, "Missing binding silently accepted");
        std::cout << "Animation bridge checks passed\n";
        return 0;
    } catch (const std::exception &e) { std::cerr << e.what() << '\n'; return 1; }
}
