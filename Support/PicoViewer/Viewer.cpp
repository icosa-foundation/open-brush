// Compile with the pinned 6.3 backend and the RawMesh patch. Keep normal Unity
// rendering active. Only the template entity belongs to the spatial scene.
#define OB_MAIN_VIEWER
#define OB_PROBE_UV
#define OB_TWO_VOLUMES
#define OB_SKETCHBOOK
#include "../PicoAdapterProbe/Ribbon.cpp"
#include "ViewerScene.h"
#include <cstdlib>

// Reuse the same volume root. Each client buffer stays comfortably below
// the size accepted for the 207k-vertex city on the Space Pro.
static SceneEntity sketchRoot{};
struct Part {
    SceneEntity entity;
    Part* next;
};
static Part* parts;
static Part** nextPart;

static int attachPart(SceneEntity& source, ModelComponent& model) {
    if (model.getMaterialCount() < 1) return -41;
    if (!secondRoot) {
        auto scene = source.getScene();
        if (!scene) return -42;
        sketchRoot = scene->createEntity();
        if (!sketchRoot.isValid()) return -43;
        sketchRoot.setName("Open Brush sketch");
        sketchRoot.getOrAddTransformComponent();
        sketchRoot.setEnabled(true);
        source.setEnabled(false);
        __atomic_store_n(&secondRoot, sketchRoot.getEntityUUID(), __ATOMIC_RELEASE);
    }
    if (!*nextPart) {
        SceneEntity child = sketchRoot.createChild();
        if (!child.isValid()) return -44;
        child.getOrAddTransformComponent().setScale({1.f, 1.f, 1.f});
        *nextPart = static_cast<Part*>(calloc(1, sizeof(Part)));
        if (!*nextPart) return -45;
        (*nextPart)->entity = child;
    }
    Part* part = *nextPart;
    if (!part->entity.isValid()) return -46;
    auto target = part->entity.getOrAddModelComponent();
    target.setMesh(model.getMesh());
    target.setMaterial(model.getMaterial(0), 0);
    part->entity.setEnabled(true);
    nextPart = &part->next;
    return 0;
}

static int uploadParts(const Vector* points, const unsigned char* colors, int vertices,
                       const unsigned* triangles, int indices) {
    constexpr unsigned capacity = 150000; // divisible by three
    nextPart = &parts;
    unsigned* map = static_cast<unsigned*>(calloc(vertices, sizeof(unsigned)));
    unsigned* used = static_cast<unsigned*>(malloc(capacity * sizeof(unsigned)));
    Vector* positions = static_cast<Vector*>(malloc(capacity * sizeof(Vector)));
    auto rgba = static_cast<unsigned char*>(malloc(capacity * 4));
    unsigned* local = static_cast<unsigned*>(malloc(capacity * sizeof(unsigned)));
    int result = map && used && positions && rgba && local ? 0 : -47;
    unsigned count = 0;
    for (unsigned start = 0; !result && start < unsigned(indices); start += capacity) {
        unsigned n = unsigned(indices) - start;
        if (n > capacity) n = capacity;
        unsigned size = 0;
        for (unsigned i = 0; i < n; ++i) {
            unsigned index = triangles[start + i];
            if (index >= unsigned(vertices)) { result = -48; break; }
            if (!map[index]) {
                used[size] = index;
                positions[size] = points[index];
                __builtin_memcpy(rgba + 4 * size, colors + 4 * index, 4);
                map[index] = ++size;
            }
            local[i] = map[index] - 1;
        }
        if (result) break;
        result = OBUpdateMeshAttributes(1, positions, size, local, n, 1, 0, rgba, 0);
        for (unsigned i = 0; i < size; ++i) map[used[i]] = 0;
        if (!result) ++count;
    }
    free(local);
    free(rgba);
    free(positions);
    free(used);
    free(map);
    for (Part* spare = *nextPart; spare; spare = spare->next)
        spare->entity.setEnabled(false);
    __android_log_print(ANDROID_LOG_INFO, "OBVolume", "parts=%u indices=%d", count, indices);
    return result;
}


extern "C" {
int InitializeSession(const char*);
int IsSessionInitialized();
int BeginFrameUpdate();
int EndFrameUpdate();
int SetDefaultActivityName(const char*);
int LoadScene(const char*);
}

static int report(const char* step, int code) {
    __android_log_print(ANDROID_LOG_INFO, "OBVolume", "%s status=%d", step, code);
    return code;
}

static int upload(const Vector* points, const unsigned char* colors, int vertices,
                 const unsigned* triangles, int indices) {
    if (!points || !colors || !triangles || vertices <= 0 || indices <= 0 || indices % 3)
        return -20;
    static bool initialized, loaded;
    if (!initialized) {
        if (report("session", InitializeSession("foundation.icosa.openbrushviewer.picospatial"))) return -21;
        initialized = true;
    }
    if (report("session check", IsSessionInitialized())) return -22;
    if (report("begin", BeginFrameUpdate())) {
        EndFrameUpdate();
        return -23;
    }
    if (!loaded) {
        report("activity", SetDefaultActivityName("com.unity3d.player.SpatialAdapterPlayerActivity"));
        // Two fixed nodes in the adapter template: camera (0) and model (1).
        // LoadScene can return success for a missing bundle key.
        int code = report("scene", LoadScene(OB_VIEWER_SCENE));
        const auto* manager = reinterpret_cast<const SceneGraphProxy::UidManager*>(application + 0x110);
        loaded = !code && report("model count", static_cast<int>(manager->getSize())) == 2;
    }
    int result = loaded ? uploadParts(points, colors, vertices, triangles, indices) : -24;
    report("upload", result);
    if (report("end", EndFrameUpdate()) && !result) return -25;
    if (!secondRoot && !result) return -26;
    return result;
}

// The adapter resolves the main Activity with JNI FindClass on subsequent
// frames. Enter through a Java native method so it has the app class loader
// even when IL2CPP calls us on a native thread. No thread switch or queue.
static JavaVM* vm;
static jclass activity;
static jmethodID submit;

extern "C" JNIEXPORT jint JNICALL JNI_OnLoad(JavaVM* javaVm, void*) {
    vm = javaVm;
    JNIEnv* env = nullptr;
    if (vm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK) return JNI_ERR;
    auto local = env->FindClass("com/unity3d/player/SpatialAdapterPlayerActivity");
    if (!local) return JNI_ERR;
    activity = static_cast<jclass>(env->NewGlobalRef(local));
    if (!activity) return JNI_ERR;
    submit = env->GetStaticMethodID(activity, "submitOnPlayerThread", "(J)I");
    return submit ? JNI_VERSION_1_6 : JNI_ERR;
}

struct SketchRequest {
    const Vector* points;
    const unsigned char* colors;
    int vertices;
    const unsigned* triangles;
    int indices;
};

extern "C" JNIEXPORT jint JNICALL
Java_com_unity3d_player_SpatialAdapterPlayerActivity_submitOnPlayerThread(JNIEnv*, jclass, jlong request) {
    const auto& data = *reinterpret_cast<const SketchRequest*>(request);
    return upload(data.points, data.colors, data.vertices, data.triangles, data.indices);
}

extern "C" __attribute__((visibility("default")))
int OBShowSketch(const Vector* points, const unsigned char* colors, int vertices,
                 const unsigned* triangles, int indices) {
    JNIEnv* env = nullptr;
    if (!vm || !submit || vm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK)
        return -30;
    SketchRequest request{points, colors, vertices, triangles, indices};
    int result = env->CallStaticIntMethod(activity, submit, reinterpret_cast<jlong>(&request));
    if (env->ExceptionCheck()) {
        env->ExceptionDescribe();
        env->ExceptionClear();
        return -31;
    }
    return result;
}
