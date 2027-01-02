// Local ARM64 experiment, pinned to the PICO 6.3 adapter in Prepare.ps1.
// Declarations for the loader's exported C++ ABI. No SDK source is included.
#include <android/log.h>
#include <cstdint>
#include <cstddef>

namespace spatialpack {
using Writer = bool (*)(unsigned char*, unsigned long, void*);
struct Vector { float x, y, z; };
struct BoundingBox { Vector center, halfExtent; };
struct RawMeshStreamLayout { uint32_t slot, offset, stride; };
struct RawMeshStreamAttribute { uint16_t semantic, format; uint32_t normalized, offset, slot; };
enum MeshIndexSizeType { UInt32 = 4 };
enum PrimitiveType { Triangles = 3 };

struct Resource { uintptr_t data[3]; };
struct RawMeshDescriptor : Resource {
    bool isValid() const;
    void release();
    ~RawMeshDescriptor() { release(); }
};
struct RawMeshDescriptorBuilder : Resource {
    RawMeshDescriptorBuilder();
    void release();
    ~RawMeshDescriptorBuilder() { release(); }
    RawMeshDescriptorBuilder& streamLayout(const RawMeshStreamLayout&);
    RawMeshDescriptorBuilder& streamAttribute(const RawMeshStreamAttribute&);
    RawMeshDescriptorBuilder& vertexCount(unsigned);
    RawMeshDescriptorBuilder& indexCount(unsigned);
    RawMeshDescriptorBuilder& indexType(MeshIndexSizeType);
    RawMeshDescriptorBuilder& boundingBox(const BoundingBox&);
    RawMeshDescriptorBuilder& isDynamic(bool);
    RawMeshDescriptorBuilder& addSubMesh(unsigned, unsigned, unsigned, const char*, PrimitiveType);
    RawMeshDescriptor build();
};
struct RawMesh : Resource {
    static RawMesh create(const RawMeshDescriptor&);
    bool isValid() const;
    bool populateVertexBuffer(unsigned, Writer, void*);
    bool populateIndicesBuffer(Writer, void*);
    void release();
    ~RawMesh() { release(); }
};
struct MeshResource : Resource {
    static MeshResource createWithRawMesh(RawMesh&&, const char*);
    bool isValid() const;
    bool updateRawMeshIndicesBuffer(Writer, void*);
    bool updateRawMeshVertexBuffer(unsigned, Writer, void*);
    void release();
    ~MeshResource() { release(); }
};
#ifdef OB_PROBE_UV
enum class MaterialBlendingMode : int { Add = 2 };
struct Material : Resource {
    bool isValid() const;
    int getType() const;
    void release();
    ~Material() { release(); }
};
struct ShaderGraphMaterial : Resource {
    static ShaderGraphMaterial castFromMaterial(const Material&);
    bool isValid() const;
    void setBlendingMode(MaterialBlendingMode);
    void setDepthWrite(bool);
    Material toMaterial() const;
    void release();
    ~ShaderGraphMaterial() { release(); }
};
#endif
struct ModelComponent {
#ifdef OB_PROBE_UV
    int getMaterialCount();
    Material getMaterial(int);
    void setMaterial(const Material&, int);
#endif
    uintptr_t data[2];
    MeshResource getMesh();
    void setMesh(const MeshResource&);
};
#ifdef OB_TWO_VOLUMES
struct Scene;
struct Vector3f { float x, y, z; };
struct TransformComponent {
    uintptr_t data[2];
    void setScale(const Vector3f&);
};
struct AppForm {
    static void bindEntity(void*, unsigned long);
    static void unbindEntity(void*);
};
#endif
struct SceneEntity {
#ifdef OB_TWO_VOLUMES
    Scene* getScene() const;
    unsigned long getEntityUUID() const;
    SceneEntity createChild();
    void setName(const char*);
    void setEnabled(bool);
    TransformComponent getOrAddTransformComponent();
#endif
    uintptr_t data[3];
    bool isValid() const;
    ModelComponent getOrAddModelComponent();
};
#ifdef OB_TWO_VOLUMES
struct Scene { SceneEntity createEntity(); };
#endif
}

using namespace spatialpack;
#ifdef OB_TWO_VOLUMES
#include <jni.h>
// Create a second scene root on the adapter thread. The Android activity only
// needs its UUID and does not construct another Unity player.
static unsigned long secondRoot;
#ifdef OB_MAIN_VIEWER
static int attachPart(SceneEntity& source, ModelComponent& model);
#else
static void prepareVolume(SceneEntity& source, ModelComponent& model) {
    if (__atomic_load_n(&secondRoot, __ATOMIC_ACQUIRE)) return;
    auto scene = source.getScene();
    if (!scene || model.getMaterialCount() < 1) return;
    auto root = scene->createEntity();
    if (!root.isValid()) return;
    root.setName("OB second volume");
    root.getOrAddTransformComponent();
    auto child = root.createChild();
    if (!child.isValid()) return;
    child.setName("OB smaller sketch");
    auto transform = child.getOrAddTransformComponent();
#ifdef OB_SKETCHBOOK
    // The planar host owns the resource but displays only the sketchbook.
    source.setEnabled(false);
    transform.setScale({1.f, 1.f, 1.f});
#else
    transform.setScale({.62f, .62f, .62f});
#endif
    auto target = child.getOrAddModelComponent();
    target.setMesh(model.getMesh());
    target.setMaterial(model.getMaterial(0), 0);
    child.setEnabled(true);
    root.setEnabled(true);
    auto id = root.getEntityUUID();
    __android_log_print(ANDROID_LOG_INFO, "OBVolumes", "source=%lu root=%lu child=%lu mesh=%d materials=%d",
        source.getEntityUUID(), id, child.getEntityUUID(), target.getMesh().isValid(), target.getMaterialCount());
    __atomic_store_n(&secondRoot, id, __ATOMIC_RELEASE);
}

#endif
extern "C" JNIEXPORT jboolean JNICALL
Java_com_unity3d_player_SecondVolumeActivity_bindVolume(JNIEnv*, jobject activity) {
    auto id = __atomic_load_n(&secondRoot, __ATOMIC_ACQUIRE);
    if (!id) return JNI_FALSE;
    AppForm::bindEntity(activity, id);
    __android_log_print(ANDROID_LOG_INFO, "OBVolumes", "bound root=%lu", id);
    return JNI_TRUE;
}

extern "C" JNIEXPORT void JNICALL
Java_com_unity3d_player_SecondVolumeActivity_unbindVolume(JNIEnv*, jobject activity) {
    AppForm::unbindEntity(activity);
    __android_log_print(ANDROID_LOG_INFO, "OBVolumes", "unbound");
}
#endif

struct SceneGraphProxy {
    struct UidManager { unsigned long getSize() const; SceneEntity getSceneEntity(int) const; };
};
extern "C" unsigned char application[] asm("_ZZN25SpatialAdapterApplication3getEvE17clientApplication");

namespace {
#ifdef OB_PROBE_UV
struct Vertex { Vector position; float color[4], uv0[2], uv1[2], uv2[2], normal[3], tangent[4]; };
static_assert(sizeof(Vertex) == 80);
#else
struct Vertex { Vector position; float color[4]; };
static_assert(sizeof(Vertex) == 28);
#endif
struct Payload {
    const Vector* positions;
    const unsigned* indices;
    unsigned vertexCapacity, indexCapacity;
#ifdef OB_PROBE_UV
    int phase;
    const unsigned char* attributes;
#endif
    bool wrotePositions = false, wroteIndices = false;
};
static float toSpatialZ(float unityZ) {
#ifdef OB_MAIN_VIEWER
    // The shared window's local origin is on its back face. Open Brush
    // frames around the centre of the one-metre volume. Reflect Z and
    // move both vertices and their bounds halfway towards the viewer.
    return .5f - unityZ;
#else
    return -unityZ;
#endif
}

bool writePositions(unsigned char* dst, unsigned long bytes, void* user) {
    auto& p = *static_cast<Payload*>(user);
    if (!dst || bytes != p.vertexCapacity * sizeof(Vertex)) return false;
    auto out = reinterpret_cast<Vertex*>(dst);
    for (unsigned i = 0; i < p.vertexCapacity; ++i) {
        const auto v = p.positions[i];
#ifdef OB_PROBE_COLOR
        // Magenta cannot come from the benchmark's cyan material tint.
        out[i] = {{v.x, v.y, toSpatialZ(v.z)}, {1.f, 0.f, 1.f, 1.f}};
#else
        out[i] = {{v.x, v.y, toSpatialZ(v.z)}, {1.f, 1.f, 1.f, 1.f}};
#endif
#ifdef OB_PROBE_UV
#ifdef OB_MAIN_VIEWER
        for (int c = 0; c < 4; ++c) out[i].color[c] = p.attributes[4 * i + c] / 255.f;
#else
        if (p.attributes) {
            // OBM3: RGBA8, float2 UV, float3 normal and float4 tangent, already Z-flipped.
            const auto* a = p.attributes + 40 * i;
            for (int c = 0; c < 4; ++c) out[i].color[c] = a[c] / 255.f;
            __builtin_memcpy(out[i].uv0, a + 4, sizeof(out[i].uv0));
            __builtin_memcpy(out[i].normal, a + 12, sizeof(out[i].normal));
            __builtin_memcpy(out[i].tangent, a + 24, sizeof(out[i].tangent));
            continue;
        }
#endif
        out[i].normal[2] = 1.f;
        out[i].tangent[0] = out[i].tangent[3] = 1.f;
        if (p.phase == -1 && i < 24) {
            // Quad corner and per-particle phase, paired with the coincident centers in PaperGrowth.
            out[i].uv1[0] = float(i & 1);
            out[i].uv1[1] = float((i >> 1) & 1);
            out[i].uv2[0] = float(i / 4) / 6.f;
            continue;
        }
        out[i].uv1[0] = p.phase == 1 ? .95f : .5f;
        out[i].uv1[1] = p.phase == 2 ? .95f : .5f;
        out[i].uv2[0] = p.phase == 3 ? .95f : .5f;
#endif
    }
    return p.wrotePositions = true;
}
bool writeIndices(unsigned char* dst, unsigned long bytes, void* user) {
    auto& p = *static_cast<Payload*>(user);
    if (!dst || bytes != p.indexCapacity * sizeof(unsigned)) return false;
    auto out = reinterpret_cast<unsigned*>(dst);
    for (unsigned i = 0; i < p.indexCapacity; ++i) out[i] = p.indices[p.indexCapacity-1-i];
    return p.wroteIndices = true;
}
}

// Called only inside SpatialAdapterRuntime.CallBackend, with a live adapter UID.
// The model owns the resource between updates. Never retain a borrowed entity.
extern "C" __attribute__((visibility("default")))
#ifdef OB_PROBE_UV
int OBUpdateMeshAttributes(int uid, const Vector* positions, unsigned vertices,
                   const unsigned* topology, unsigned indices, int bind, int phase, const unsigned char* attributes, int additive) {
#else
int OBUpdateMesh(int uid, const Vector* positions, unsigned vertices,
                 const unsigned* topology, unsigned indices, int bind) {
#endif
    if (!vertices || !indices || indices % 3 || (bind && !topology)) return -13;
    if (uid < 0 || !positions) return -1;
    auto manager = reinterpret_cast<const SceneGraphProxy::UidManager*>(application + 0x110);
    auto entity = manager->getSceneEntity(uid);
    if (!entity.isValid()) return -2;
    auto model = entity.getOrAddModelComponent();
    Payload data{positions, topology, vertices, indices};
#ifdef OB_PROBE_UV
    data.phase = phase;
    data.attributes = attributes;
#endif
    if (!bind) {
        auto mesh = model.getMesh();
        if (!mesh.isValid()) return -3;
        if (!mesh.updateRawMeshVertexBuffer(0, writePositions, &data) || !data.wrotePositions) return -4;
        if (topology && (!mesh.updateRawMeshIndicesBuffer(writeIndices, &data) || !data.wroteIndices)) return -14;
        return 0;
    }
    RawMeshDescriptorBuilder builder;
    builder.streamLayout({0, 0, sizeof(Vertex)});
    builder.streamAttribute({0, 524, 0, 0, 0}); // POSITION, FLOAT3
    // The adapter material reads vertex color even for a constant tint.
    builder.streamAttribute({1, 2576, 0, offsetof(Vertex, color), 0}); // COLOR, FLOAT4
#ifdef OB_PROBE_UV
    // MeshVertexAttribute UV2 follows joint weights in PICO 6.3.
    builder.streamAttribute({2, 264, 0, offsetof(Vertex, uv0), 0});
    builder.streamAttribute({3, 264, 0, offsetof(Vertex, uv1), 0});
    builder.streamAttribute({8, 264, 0, offsetof(Vertex, uv2), 0});
    builder.streamAttribute({5, 524, 0, offsetof(Vertex, normal), 0});
    builder.streamAttribute({4, 2576, 0, offsetof(Vertex, tangent), 0});
#endif
    builder.vertexCount(vertices);
    builder.indexCount(indices);
    builder.indexType(UInt32);
    builder.isDynamic(true);
#ifdef OB_MAIN_VIEWER
    // Bound the referenced geometry only. Playback can submit collapsed
    // meshes. Space Pro rejected 0.1 mm half-extents and accepted 0.5 mm.
    Vector lo = positions[topology[0]], hi = lo;
    for (unsigned i = 1; i < indices; ++i) {
        const auto& p = positions[topology[i]];
        if (p.x < lo.x) lo.x = p.x;
        if (p.y < lo.y) lo.y = p.y;
        if (p.z < lo.z) lo.z = p.z;
        if (p.x > hi.x) hi.x = p.x;
        if (p.y > hi.y) hi.y = p.y;
        if (p.z > hi.z) hi.z = p.z;
    }
    auto half = [](float span) { return span < .001f ? .0005f : span * .5f; };
    builder.boundingBox({{.5f * (lo.x + hi.x), .5f * (lo.y + hi.y), toSpatialZ(.5f * (lo.z + hi.z))},
                         {half(hi.x - lo.x), half(hi.y - lo.y), half(hi.z - lo.z)}});
#else
    builder.boundingBox({{0,0,0}, {.3f,.3f,.3f}});
#endif
    builder.addSubMesh(0, indices, 0, "Ribbon", Triangles);
    auto desc = builder.build();
    if (!desc.isValid()) return -5;
    auto raw = RawMesh::create(desc);
    if (!raw.isValid()) return -6;
    if (!raw.populateVertexBuffer(0, writePositions, &data) || !data.wrotePositions) return -7;
    if (!raw.populateIndicesBuffer(writeIndices, &data) || !data.wroteIndices) return -8;
    auto mesh = MeshResource::createWithRawMesh(static_cast<RawMesh&&>(raw), "OBRibbon");
    if (!mesh.isValid()) return -9;
#ifdef OB_MAIN_VIEWER
    // The probe below verifies writability with a second copy of every vertex.
    // During playback the populated RawMesh is already ready for display.
    model.setMesh(mesh);
    return attachPart(entity, model);
#else
#ifdef OB_PROBE_UV
    auto logMaterial = [&](const char* stage) {
        int count = model.getMaterialCount();
        int type = -1;
        if (count > 0) {
            auto material = model.getMaterial(0);
            if (material.isValid()) type = material.getType();
        }
        __android_log_print(ANDROID_LOG_INFO, "OBAdapter", "%s materials=%d type=%d", stage, count, type);
    };
    logMaterial("before");
#endif
    model.setMesh(mesh);
#ifdef OB_PROBE_UV
    logMaterial("after");
    if (additive) {
        if (model.getMaterialCount() < 1) return -14;
        auto graph = ShaderGraphMaterial::castFromMaterial(model.getMaterial(0));
        if (!graph.isValid()) return -15;
        graph.setBlendingMode(MaterialBlendingMode::Add);
        graph.setDepthWrite(false);
        model.setMaterial(graph.toMaterial(), 0);
        __android_log_print(ANDROID_LOG_INFO, "OBAdapter", "Graph ADD enabled, depth write disabled");
    }
#endif
    // Confirm that the adapter model returns a writable resource, even when
    // headset tracking is lost before the first benchmark frame. Outside timing.
    auto attached = model.getMesh();
    if (!attached.isValid()) return -11;
    data.wrotePositions = false;
    if (!attached.updateRawMeshVertexBuffer(0, writePositions, &data) || !data.wrotePositions) return -12;
    __android_log_print(ANDROID_LOG_INFO, "OBAdapter", "Verified attached buffer uid=%d vertices=%u indices=%u", uid, vertices, indices);
#ifdef OB_TWO_VOLUMES
    prepareVolume(entity, model);
#endif
    return 0;
#endif
}
