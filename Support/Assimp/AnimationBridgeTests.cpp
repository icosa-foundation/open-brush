// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
#include "Bridge.cpp"
#include <iostream>
#include <filesystem>
#include <fstream>
#include <iterator>
#include <regex>

static void require(bool condition, const char *message) {
    if (!condition) throw std::runtime_error(message);
}
static void checkUnsupportedDeformation(const std::filesystem::path &directory) {
    std::ifstream input(directory / "bridge-animation-ascii.fbx", std::ios::binary);
    std::string linear((std::istreambuf_iterator<char>(input)), std::istreambuf_iterator<char>());
    require(linear.find("8452") != std::string::npos, "Missing linear key flags in generated fixture");
    auto reject = [&](const std::string &name, const std::string &source, const char *diagnostic) {
        auto path = directory / ("unsupported-" + name + ".fbx");
        { std::ofstream output(path, std::ios::binary); output << source; }
        std::unique_ptr<Scene> animated(static_cast<Scene *>(ob_fbx_load_animated(path.string().c_str())));
        require(!animated, "Unsupported FBX deformation was silently imported");
        require(std::string(ob_fbx_error()).find(diagnostic) != std::string::npos,
            "Unsupported deformation did not report the expected diagnostic");
        std::unique_ptr<Scene> fallback(static_cast<Scene *>(ob_fbx_load(path.string().c_str())));
        require(fallback != nullptr, "Static import changed when opting out of animation fidelity checks");
        std::filesystem::remove(path);
    };
    for (const auto &test : {std::make_pair("stepped", "8450"), std::make_pair("cubic", "8456")}) {
        std::string source = linear;
        size_t offset = 0;
        while ((offset = source.find("8452", offset)) != std::string::npos) {
            source.replace(offset, 4, test.second);
            offset += 4;
        }
        reject(test.first, source, "Unsupported FBX animation interpolation");
    }
    const std::string skinType = "SkinningType: \"Linear\"";
    size_t skinOffset = linear.find(skinType);
    require(skinOffset != std::string::npos, "Missing skinning type in generated fixture");
    for (const char *type : {"DualQuaternion", "Blend"}) {
        std::string source = linear;
        source.replace(skinOffset, skinType.size(), std::string("SkinningType: \"") + type + "\"");
        reject(type, source, "Unsupported FBX skinning type");
    }
    const std::string cluster = "\"Cluster\" {";
    size_t clusterOffset = linear.find(cluster);
    require(clusterOffset != std::string::npos, "Missing cluster in generated fixture");
    for (const char *mode : {"Additive", "Total1"}) {
        std::string source = linear;
        source.insert(clusterOffset + cluster.size(), std::string("\n\tMode: \"") + mode + "\"\n");
        reject(mode, source, "Unsupported FBX cluster mode");
    }
    std::regex layerPattern("AnimationLayer: ([0-9]+)");
    auto firstLayer = std::sregex_iterator(linear.begin(), linear.end(), layerPattern);
    require(firstLayer != std::sregex_iterator(), "Missing animation layers");
    auto secondLayer = firstLayer; ++secondLayer;
    require(secondLayer != std::sregex_iterator(), "Missing second animation layer");
    std::smatch stack, connections;
    require(std::regex_search(linear, stack, std::regex("AnimationStack: ([0-9]+)")) &&
        std::regex_search(linear, connections, std::regex("Connections:[^{]*\\{")), "Missing animation stack/connections");
    std::string layered = linear;
    layered.insert(connections.position() + connections.length(),
        "\n\tC: \"OO\", " + (*secondLayer)[1].str() + ", " + stack[1].str() + "\n");
    reject("layers", layered, "Unsupported FBX animation layers");
}
static void checkWriter(const std::filesystem::path &directory) {
    std::unique_ptr<Scene> s(static_cast<Scene *>(ob_fbx_create()));
    require(s != nullptr, ob_fbx_error());
    const float color[] = {1, 1, 1, 1}, emission[] = {0, 0, 0};
    int material = ob_fbx_add_material(s.get(), "material", color, emission, 0, 1, "", "", "");
    const float positions[] = {1, 0, 0, 0, 1, 0, 0, 0, 0};
    const int32_t triangles[] = {0, 1, 2};
    int mesh = ob_fbx_add_mesh(s.get(), "face", material, 3, 3, positions, nullptr, nullptr, nullptr,
        nullptr, nullptr, nullptr, nullptr, triangles);
    const float identity[] = {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
    require(mesh >= 0 && ob_fbx_add_node(s.get(), "mesh", 0, mesh, identity) >= 0, ob_fbx_error());
    int joint = ob_fbx_add_node(s.get(), "joint", 0, -1, identity);
    const ObVertexWeight weights[] = {{0, 1}, {1, 1}, {2, 1}};
    require(ob_add_bone(s.get(), mesh, joint, identity, 3, weights) == 0, ob_fbx_error());
    const float target[] = {1.25f, 0, 0, 0, 1.5f, 0, 0, 0, 0.75f};
    require(ob_add_morph_target(s.get(), mesh, "smile", 0.25f, 3, target, nullptr, nullptr) == 0, ob_fbx_error());
    ObTransformKey p[] = {{0, 0, 0, 0, 0, aiAnimInterpolation_Linear}, {24, 0.5f, 1, 2, 0, aiAnimInterpolation_Linear}};
    ObTransformKey r[] = {{0, -0.50133f, -0.49867f, -0.49867f, 0.50133f, aiAnimInterpolation_Linear},
        {24, 0, 0, 0.70710678f, 0.70710678f, aiAnimInterpolation_Linear}};
    ObTransformKey scale[] = {{0, 1, 1, 1, 0, aiAnimInterpolation_Linear}, {24, 2, 3, 4, 0, aiAnimInterpolation_Linear}};
    const double times[] = {0, 24}, morphWeights[] = {-0.25, 0.75};
    const int32_t offsets[] = {0, 1, 2}; const uint32_t targets[] = {0, 0};
    for (const auto *name : {"takeA", "takeB"}) {
        int clip = ob_add_animation(s.get(), name, 24, 24);
        require(clip >= 0, ob_fbx_error());
        p[0].interpolation = aiAnimInterpolation_Step;
        require(ob_add_node_channel(s.get(), clip, joint, 1, 1, 2, p, 2, r, 2, scale) == -1,
            "Unsupported export interpolation silently accepted");
        p[0].interpolation = aiAnimInterpolation_Linear;
        require(ob_add_node_channel(s.get(), clip, joint, 2, 1, 2, p, 2, r, 2, scale) == -1,
            "Unsupported export extrapolation silently accepted");
        require(ob_add_node_channel(s.get(), clip, joint, 1, 1, 2, p, 2, r, 2, scale) == 0, ob_fbx_error());
        require(ob_add_node_channel(s.get(), clip, joint, 1, 1, 2, p, 2, r, 2, scale) == -1,
            "Duplicate export node channel accepted");
        require(ob_add_morph_channel(s.get(), clip, mesh, 2, times, offsets, 2, targets, morphWeights) == 0, ob_fbx_error());
    }
    const int32_t badOffsets[] = {0, 2, 1};
    require(ob_add_morph_channel(s.get(), 0, mesh, 2, times, badOffsets, 2, targets, morphWeights) == -1,
        "Invalid morph buffer offsets accepted");
    for (int binary : {0, 1}) {
        auto path = directory / (binary ? "bridge-animation-binary.fbx" : "bridge-animation-ascii.fbx");
        require(ob_fbx_write(s.get(), path.string().c_str(), binary) == 0, ob_fbx_error());
        std::unique_ptr<Scene> loaded(static_cast<Scene *>(ob_fbx_load_animated(path.string().c_str())));
        require(loaded != nullptr, ob_fbx_error());
        require(ob_animation_count(loaded.get()) == 2, "Export lost a clip");
        for (int clip = 0; clip < 2; ++clip) {
            ObAnimation a{};
            require(ob_animation(loaded.get(), clip, &a) == 0 && a.node_channels > 0 && a.morph_channels > 0 &&
                std::abs(a.duration / a.ticks_per_second - 1) < 1e-6, "Round-trip clip timing/channels lost");
            ObNodeChannel c{}; ObTransformKey key{};
            require(ob_node_channel(loaded.get(), clip, 0, &c) == 0 && c.scales >= 2, "Scale animation lost");
            require(ob_transform_key(loaded.get(), clip, 0, 2, c.scales - 1, &key) == 0 &&
                std::abs(key.x - 2) < 1e-5 && std::abs(key.z - 4) < 1e-5, "Scale curve values changed");
            require(ob_transform_key(loaded.get(), clip, 0, 1, 0, &key) == 0, ob_fbx_error());
            aiQuaternion expected(r[0].w, r[0].x, r[0].y, r[0].z); expected.Normalize();
            auto expectedMatrix = expected.GetMatrix();
            auto actualMatrix = aiQuaternion(key.w, key.x, key.y, key.z).GetMatrix();
            float rotationError = 0;
            for (unsigned row = 0; row < 3; ++row)
                for (unsigned column = 0; column < 3; ++column)
                    rotationError = std::max(rotationError, std::abs(expectedMatrix[row][column] - actualMatrix[row][column]));
            if (rotationError >= 1e-6f) std::cerr << "Near-gimbal matrix error: " << std::scientific << rotationError << '\n';
            require(rotationError < 1e-6f, "Near-gimbal quaternion changed during FBX Euler conversion");
            ObMorphKey morph{};
            require(ob_morph_key(loaded.get(), clip, 0, 0, &morph) == 0 && morph.count == 1 &&
                std::abs(morph.weights[0] + 0.25) < 1e-5, "Negative morph curve changed");
            require(ob_morph_binding_count(loaded.get(), clip, 0) == 1 && ob_morph_binding(loaded.get(), clip, 0, 0) == 0,
                "Imported node-slot morph binding did not resolve to the mesh index");
        }
        ObMeshDeformation deformation{}; ObMorphTarget morph{};
        require(ob_mesh_deformation(loaded.get(), 0, &deformation) == 0 && deformation.bones == 1 && deformation.targets == 1,
            "Export lost skin/morph data");
        require(ob_morph_target(loaded.get(), 0, 0, &morph) == 0 && std::abs(morph.weight - 0.25f) < 1e-6,
            "Export lost default morph weight");
        require(ob_add_animation(s.get(), "after seal", 24, 24) == -1, "Sealed scene remained writable");
        if (!binary) checkUnsupportedDeformation(directory);
        std::filesystem::remove(path);
    }
}
static void checkDeformationSeams(const std::filesystem::path &directory) {
    std::unique_ptr<Scene> s(static_cast<Scene *>(ob_fbx_create()));
    const float color[] = {1, 1, 1, 1}, emission[] = {0, 0, 0};
    int material = ob_fbx_add_material(s.get(), "seam material", color, emission, 0, 1, "", "", "");
    // Coincident vertices deliberately belong to different bones and have
    // different morph displacements. Position-only welding destroys this seam.
    const float positions[] = {1, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0};
    const int32_t indices[] = {0, 1, 2, 3, 1, 2};
    int mesh = ob_fbx_add_mesh(s.get(), "seam", material, 4, 6, positions, nullptr, nullptr, nullptr,
        nullptr, nullptr, nullptr, nullptr, indices);
    const float identity[] = {1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1, 0, 0, 0, 0, 1};
    ob_fbx_add_node(s.get(), "seam mesh", 0, mesh, identity);
    int a = ob_fbx_add_node(s.get(), "boneA", 0, -1, identity);
    int b = ob_fbx_add_node(s.get(), "boneB", 0, -1, identity);
    const ObVertexWeight wa[] = {{0, 1}, {1, 1}, {2, 1}}, wb[] = {{3, 1}};
    require(ob_add_bone(s.get(), mesh, a, identity, 3, wa) >= 0 && ob_add_bone(s.get(), mesh, b, identity, 1, wb) >= 0, ob_fbx_error());
    const float target[] = {1.25f, 0, 0, 0, 1, 0, 0, 0, 0, 1.75f, 0, 0};
    require(ob_add_morph_target(s.get(), mesh, "seam shape", 0, 4, target, nullptr, nullptr) >= 0, ob_fbx_error());
    for (int binary : {0, 1}) {
        auto path = directory / (binary ? "deformation-seam-binary.fbx" : "deformation-seam-ascii.fbx");
        require(ob_fbx_write(s.get(), path.string().c_str(), binary) == 0, ob_fbx_error());
        std::unique_ptr<Scene> loaded(static_cast<Scene *>(ob_fbx_load_animated(path.string().c_str())));
        require(loaded != nullptr, ob_fbx_error());
        const auto &m = *loaded->data->mMeshes[0];
        unsigned first = m.mFaces[0].mIndices[0], second = m.mFaces[1].mIndices[0];
        float firstA = 0, firstB = 0, secondA = 0, secondB = 0;
        for (unsigned bone = 0; bone < m.mNumBones; ++bone)
            for (unsigned weight = 0; weight < m.mBones[bone]->mNumWeights; ++weight) {
                const auto &w = m.mBones[bone]->mWeights[weight];
                bool isA = std::string(m.mBones[bone]->mName.C_Str()) == "boneA";
                if (w.mVertexId == first) (isA ? firstA : firstB) += w.mWeight;
                if (w.mVertexId == second) (isA ? secondA : secondB) += w.mWeight;
            }
        require(firstA == 1 && firstB == 0 && secondA == 0 && secondB == 1, "Coincident vertices lost their distinct skin weights");
        require(std::abs(m.mAnimMeshes[0]->mVertices[first].x - 1.25f) < 1e-6 &&
            std::abs(m.mAnimMeshes[0]->mVertices[second].x - 1.75f) < 1e-6, "Coincident vertices lost their distinct morph offsets");
        std::filesystem::remove(path);
    }
}
int main(int argc, char **argv) {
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

        require(ob_fbx_abi() == 10 && ob_animation_count(&s) == 1, "ABI/count mismatch");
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
        require(ob_morph_binding_count(&s, 0, 0) == 1 && ob_morph_binding(&s, 0, 0, 0) == 0,
            "Mesh-name morph binding did not resolve");
        m.mName = "missing mesh";
        require(ob_morph_binding_count(&s, 0, 0) == -1, "Missing morph mesh silently accepted");
        m.mName = "face";
        require(ob_animation(&s, -1, &clip) == -1 && ob_node_channel(&s, 0, 1, &channel) == -1 &&
            ob_transform_key(&s, 0, 0, 3, 0, &key) == -1 && ob_animation(&s, 0, nullptr) == -1,
            "Invalid request was accepted");
        data.mRootNode->mName = "joint";
        require(ob_bone(&s, 0, 0, &bone) == -1 && std::string(ob_fbx_error()).find("Ambiguous") != std::string::npos,
            "Ambiguous binding silently accepted");
        data.mRootNode->mName = "root"; c.mNodeName = "missing";
        require(ob_node_channel(&s, 0, 0, &channel) == -1, "Missing binding silently accepted");
        require(argc == 2, "Pass the build directory for generated test fixtures");
        checkWriter(argv[1]);
        checkDeformationSeams(argv[1]);
        std::cout << "Animation bridge checks passed\n";
        return 0;
    } catch (const std::exception &e) { std::cerr << e.what() << '\n'; return 1; }
}
