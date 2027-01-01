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

extern "C" __attribute__((visibility("default")))
int OBShowSketch(const Vector* points, const unsigned char* colors, int vertices,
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
        loaded = !code && report("model count", manager->getSize()) == 2;
    }
    int result = loaded ? OBUpdateMeshAttributes(1, points, vertices, triangles, indices,
                                                 1, 0, colors, 0) : -24;
    report("upload", result);
    if (report("end", EndFrameUpdate()) && !result) return -25;
    if (!secondRoot && !result) return -26;
    return result;
}
