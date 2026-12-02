// Copyright 2026 The Open Brush Authors. Licensed under the Apache License,
// Version 2.0. Include the implementation to construct an aiMaterial
// independently of a file parser.
#include "Bridge.cpp"
#include <iostream>
void require(bool condition, const char *message) {
    if (!condition)
        throw std::runtime_error(message);
}
bool near(float a, float b) { return std::abs(a - b) < 0.00001f; }
void checkImport(const std::string &path, bool stl, bool colored) {
    std::unique_ptr<Scene> s(static_cast<Scene *>(ob_fbx_load(path.c_str())));
    require(s != nullptr, ob_fbx_error());
    ObFbxSettings settings{};
    require(ob_fbx_settings(s.get(), &settings) == 0, "Import settings unavailable");
    require(near(settings.unit_meters, stl ? 0.001f : 1.0f), "Incorrect format unit policy");
    aiVector3D minimum(1e9f, 1e9f, 1e9f), maximum(-1e9f, -1e9f, -1e9f);
    std::vector<aiMatrix4x4> world(s->nodes.size());
    int vertices = 0;
    for (size_t i = 0; i < s->nodes.size(); ++i) {
        const auto *node = s->nodes[i];
        world[i] = s->parents[i] < 0 ? node->mTransformation : world[s->parents[i]] * node->mTransformation;
        for (unsigned j = 0; j < node->mNumMeshes; ++j) {
            const auto *mesh = s->data->mMeshes[node->mMeshes[j]];
            require(mesh->mNumFaces == 1 && mesh->mFaces[0].mNumIndices == 3, "Triangle topology changed");
            vertices += mesh->mNumVertices;
            if (colored)
                require(mesh->mColors[0] && near(mesh->mColors[0][0].r, 1) && near(mesh->mColors[0][0].g, 0),
                        "STL facet colour lost");
            if (!stl) {
                const auto *material = s->data->mMaterials[mesh->mMaterialIndex];
                require(material->GetTextureCount(aiTextureType_DIFFUSE) == 1 && mesh->mTextureCoords[0],
                        "3DS texture/UV missing");
                ObFbxMaterial info{};
                require(ob_fbx_material(s.get(), mesh->mMaterialIndex, &info) == 0 && near(info.roughness, 0.25f),
                        "3DS Phong mapping failed");
            }
            for (unsigned v = 0; v < mesh->mNumVertices; ++v) {
                auto point = world[i] * mesh->mVertices[v];
                aiVector3D unity(-point[settings.right_axis] * settings.right_sign,
                                 point[settings.up_axis] * settings.up_sign,
                                 -point[settings.front_axis] * settings.front_sign);
                unity *= settings.unit_meters;
                for (int axis = 0; axis < 3; ++axis) {
                    minimum[axis] = std::min(minimum[axis], unity[axis]);
                    maximum[axis] = std::max(maximum[axis], unity[axis]);
                }
            }
        }
    }
    auto size = maximum - minimum;
    require(vertices == 3 && near(size.x, 0.5f) && near(size.y, 1) && near(size.z, 0),
            "Import world size/axes changed");
}
int main(int argc, char **argv) {
    try {
        std::unique_ptr<Scene> s(static_cast<Scene *>(ob_fbx_create()));
        const float color[] = {0.2f, 0.4f, 0.8f, 0.35f}, emission[] = {0.3f, 0.2f, 0.1f};
        require(ob_fbx_abi() == 10, "Unexpected ABI");
        require(ob_assimp_supports_extension(".STL") == 1 && ob_assimp_supports_extension(".3ds") == 1 &&
                    ob_assimp_supports_extension(".fbx") == 1 && ob_assimp_supports_extension(".obj") == 0,
                "Import capabilities differ from enabled formats");
        int index = ob_fbx_add_material(s.get(), "Legacy", color, emission, 0, 1, "", "", "");
        require(index == 0, "Material creation failed");
        ObFbxMaterial details{};
        details.specular_strength = 0.6f;
        details.bump_scale = 0.2f;
        details.specular[0] = 0.7f;
        details.shininess = 30;
        details.normal_scale = 0.75f;
        details.occlusion_strength = 0.6f;
        details.alpha_mode = 1;
        details.alpha_cutoff = 0.4f;
        details.two_sided = 1;
        require(ob_fbx_set_material_details(s.get(), index, &details) == 0, "Details setter failed");
        s->materials[0]->RemoveProperty(AI_MATKEY_ROUGHNESS_FACTOR);
        ObMaterialTexture texture{};
        texture.path = "textures/color.png";
        texture.uv_channel = 1;
        texture.wrap_u = 1;
        texture.wrap_v = 2;
        texture.scale[0] = 2;
        texture.scale[1] = 3;
        texture.offset[0] = 0.25f;
        texture.rotation = 0.5f;
        texture.strength = 0.8f;
        texture.operation = aiTextureOp_SmoothAdd;
        texture.axis[2] = 1;
        require(ob_fbx_set_material_texture(s.get(), index, OB_BASE_COLOR, &texture) == 0, "Texture setter failed");
        ObMaterialTexture height = texture;
        height.path = "height.png";
        height.mapping = aiTextureMapping_BOX;
        require(ob_fbx_set_material_texture(s.get(), index, OB_HEIGHT, &height) == 0, "Height setter failed");
        ObMaterialTexture second = texture;
        second.path = "detail.png";
        require(ob_set_material_texture_layer(s.get(), index, OB_BASE_COLOR, 1, &second) == 0,
                "Second layer setter failed");
        ObMaterialExtensions extensions{};
        extensions.clearcoat = .7f;
        extensions.clearcoat_roughness = .2f;
        extensions.clearcoat_normal_scale = .4f;
        extensions.sheen[1] = .6f;
        extensions.sheen_roughness = .8f;
        extensions.transmission = .9f;
        extensions.thickness = .3f;
        extensions.attenuation[0] = .2f;
        extensions.attenuation_distance = 2;
        extensions.ior = 1.33f;
        extensions.anisotropy = .5f;
        extensions.anisotropy_rotation = .6f;
        extensions.specular_weight = .4f;
        extensions.flags = 3;
        require(ob_set_material_extensions(s.get(), 0, &extensions) == 0, "Material extensions setter failed");
        ObMaterialTexture coat = texture;
        coat.path = "coat-normal.png";
        require(ob_fbx_set_material_texture(s.get(), 0, OB_CLEARCOAT_NORMAL, &coat) == 0,
                "Clearcoat normal slot failed");
        ObMaterialTexture specular = texture;
        specular.path = "specular-weight.png";
        require(ob_fbx_set_material_texture(s.get(), 0, OB_SPECULAR_WEIGHT, &specular) == 0,
                "Specular weight slot failed");
        specular.path = "specular-color.png";
        require(ob_fbx_set_material_texture(s.get(), 0, OB_SPECULAR, &specular) == 0, "Specular colour slot failed");
        seal(*s);
        s->strings.resize(1);
        readMaterialStrings(s->data->mMaterials[0], s->strings[0]);
        ObFbxMaterial result{};
        require(ob_fbx_material(s.get(), 0, &result) == 0, "Material getter failed");
        require(near(result.roughness, 0.25f), "Phong roughness conversion failed");
        require(near(result.color[3], 0.35f) && near(result.emission[0], 0.3f), "Opacity or emission changed");
        require(near(result.normal_scale, 0.75f) && near(result.occlusion_strength, 0.6f), "Normal/AO factors lost");
        require(near(result.specular_strength, 0.6f) && (result.properties & 9) == 9, "Legacy material intent lost");
        require(result.two_sided == 1 && result.alpha_mode == 1 && near(result.alpha_cutoff, 0.4f),
                "Alpha settings lost");
        ObMaterialTexture read{};
        require(ob_fbx_material_texture(s.get(), 0, OB_BASE_COLOR, &read) == 1, "Diffuse fallback failed");
        require(std::string(read.path) == texture.path && read.uv_channel == 1, "Texture identity lost");
        require(read.operation == aiTextureOp_SmoothAdd && read.layers == 2 && near(read.strength, 0.8f),
                "Texture operation lost");
        require(read.wrap_u == 1 && read.wrap_v == 2 && near(read.scale[1], 3) && near(read.rotation, 0.5f),
                "Texture coordinates lost");
        require(ob_fbx_material_texture(s.get(), 0, OB_NORMAL, &read) == 0, "Missing texture should be absent");
        require(ob_fbx_material_texture(s.get(), 0, 99, &read) == -1, "Invalid slot should fail");
        if (argc == 2) {
            std::string directory(argv[1]);
            checkImport(directory + "/triangle.3ds", false, false);
            checkImport(directory + "/triangle-ascii.stl", true, false);
            checkImport(directory + "/triangle-color.stl", true, true);
            std::cout << "Static imports: 3DS master scale/material/UV, ASCII STL and coloured binary STL passed\n";
        }
        std::cout << "Material bridge: factors, Phong fallback, alpha modes, "
                     "texture metadata and bounds passed\n";
        return 0;
    } catch (const std::exception &e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
