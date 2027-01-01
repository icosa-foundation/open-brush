// Compile with the pinned 6.3 backend and the RawMesh patch. Keep normal Unity
// rendering active. Only the template entity belongs to the spatial scene.
#define OB_MAIN_VIEWER
#define OB_PROBE_UV
#define OB_TWO_VOLUMES
#define OB_SKETCHBOOK
#include "../PicoAdapterProbe/Ribbon.cpp"
#include "ViewerScene.h"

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
    int result = loaded ? OBUpdateMeshAttributes(1, points, vertices, triangles, indices,
                                                 1, 0, colors, 0) : -24;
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
