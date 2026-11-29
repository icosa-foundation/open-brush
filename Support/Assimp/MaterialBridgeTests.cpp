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
int main() {
    try {
        std::unique_ptr<Scene> s(static_cast<Scene *>(ob_fbx_create()));
        const float color[] = {0.2f, 0.4f, 0.8f, 0.35f}, emission[] = {0.3f, 0.2f, 0.1f};
        require(ob_fbx_abi() == 3, "Unexpected ABI");
        int index = ob_fbx_add_material(s.get(), "Legacy", color, emission, 0, 1, "", "", "");
        require(index == 0, "Material creation failed");
        ObFbxMaterial details{};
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
        require(ob_fbx_set_material_texture(s.get(), index, OB_BASE_COLOR, &texture) == 0, "Texture setter failed");
        seal(*s);
        s->strings.resize(1);
        readMaterialStrings(s->data->mMaterials[0], s->strings[0]);
        ObFbxMaterial result{};
        require(ob_fbx_material(s.get(), 0, &result) == 0, "Material getter failed");
        require(near(result.roughness, 0.25f), "Phong roughness conversion failed");
        require(near(result.color[3], 0.35f) && near(result.emission[0], 0.3f), "Opacity or emission changed");
        require(near(result.normal_scale, 0.75f) && near(result.occlusion_strength, 0.6f), "Normal/AO factors lost");
        require(result.two_sided == 1 && result.alpha_mode == 1 && near(result.alpha_cutoff, 0.4f),
                "Alpha settings lost");
        ObMaterialTexture read{};
        require(ob_fbx_material_texture(s.get(), 0, OB_BASE_COLOR, &read) == 1, "Diffuse fallback failed");
        require(std::string(read.path) == texture.path && read.uv_channel == 1, "Texture identity lost");
        require(read.wrap_u == 1 && read.wrap_v == 2 && near(read.scale[1], 3) && near(read.rotation, 0.5f),
                "Texture coordinates lost");
        require(ob_fbx_material_texture(s.get(), 0, OB_NORMAL, &read) == 0, "Missing texture should be absent");
        require(ob_fbx_material_texture(s.get(), 0, 99, &read) == -1, "Invalid slot should fail");
        std::cout << "Material bridge: factors, Phong fallback, alpha modes, "
                     "texture metadata and bounds passed\n";
        return 0;
    } catch (const std::exception &e) {
        std::cerr << e.what() << '\n';
        return 1;
    }
}
