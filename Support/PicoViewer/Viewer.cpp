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
    int indices;
};
// The first slot is the in-progress brush. Every Batch keeps its own slot
// until the next sketch, so completed geometry survives subsequent updates.
static Part** slots;
static size_t slotCount;
static Part** nextPart;
static long long visibleIndices;

static void hideParts(Part* part) {
    for (; part; part = part->next) {
        if (part->indices) {
            part->entity.setEnabled(false);
            visibleIndices -= part->indices;
            part->indices = 0;
        }
    }
}

static bool ensureSlot(unsigned slot) {
    if (slot >= slotCount) {
        size_t capacity = (size_t(slot) + 1) * 2;
        auto grown = static_cast<Part**>(calloc(capacity, sizeof(Part*)));
        if (!grown) return false;
        if (slots) __builtin_memcpy(grown, slots, slotCount * sizeof(Part*));
        free(slots);
        slots = grown;
        slotCount = capacity;
    }
    nextPart = slots + slot;
    return true;
}

static int partIndices;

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
    visibleIndices += partIndices - part->indices;
    part->indices = partIndices;
    nextPart = &part->next;
    return 0;
}

// Clip in viewer coordinates after the thumbnail transform. The default
// volume is one metre across, with proportional resizing by the system.
static constexpr float halfWindow = .5f;

static unsigned outside(Vector p) {
    return (p.x < -halfWindow) | ((p.x > halfWindow) << 1) |
           ((p.y < -halfWindow) << 2) | ((p.y > halfWindow) << 3) |
           ((p.z < -halfWindow) << 4) | ((p.z > halfWindow) << 5);
}

struct ClipVertex {
    Vector p;
    float color[4];
    int source;

    float& axis(int i) { return i == 0 ? p.x : i == 1 ? p.y : p.z; }
};

// Sutherland-Hodgman. A plane adds at most one vertex to a convex
// polygon. Keep winding and interpolate RGBA before rounding back to bytes.
static int clipTriangle(ClipVertex* polygon, unsigned planes) {
    ClipVertex scratch[9];
    int count = 3;
    for (int face = 0; face < 6 && count >= 3; ++face) {
        if (!(planes & (1u << face))) continue;
        int axis = face / 2;
        float sign = face & 1 ? 1.f : -1.f;
        int n = 0;
        ClipVertex a = polygon[count - 1];
        float da = halfWindow - sign * a.axis(axis);
        for (int i = 0; i < count; ++i) {
            ClipVertex b = polygon[i];
            float db = halfWindow - sign * b.axis(axis);
            if ((da < 0 && db > 0) || (da > 0 && db < 0)) {
                float t = da / (da - db);
                ClipVertex& v = scratch[n++];
                v.source = -1;
                for (int k = 0; k < 3; ++k)
                    v.axis(k) = a.axis(k) + t * (b.axis(k) - a.axis(k));
                v.axis(axis) = sign * halfWindow;
                for (int k = 0; k < 4; ++k)
                    v.color[k] = a.color[k] + t * (b.color[k] - a.color[k]);
            }
            if (db >= 0) scratch[n++] = b;
            a = b;
            da = db;
        }
        __builtin_memcpy(polygon, scratch, n * sizeof(ClipVertex));
        count = n;
    }
    return count;
}

static int uploadParts(const Vector* points, const unsigned char* colors, int vertices,
                       const unsigned* triangles, int indices) {
    constexpr unsigned capacity = 150000;
    unsigned any = 0, common = 63;
    for (int i = 0; i < indices; ++i) {
        if (triangles[i] >= unsigned(vertices)) return -48;
        unsigned mask = outside(points[triangles[i]]);
        any |= mask;
        common &= mask;
    }
    if (common) return 0; // applyChanges hides unused parts of this slot.
    if (!any && unsigned(vertices) <= capacity && unsigned(indices) <= capacity) {
        partIndices = indices;
        return OBUpdateMeshAttributes(1, points, vertices, triangles, indices, 1, 0, colors, 0);
    }

    // A triangle cut by all six planes yields at most seven triangles.
    unsigned limit = indices > int(capacity / 7) ? capacity : indices * 7;
    unsigned* map = static_cast<unsigned*>(calloc(vertices, sizeof(unsigned)));
    unsigned* used = static_cast<unsigned*>(malloc(limit * sizeof(unsigned)));
    Vector* positions = static_cast<Vector*>(malloc(limit * sizeof(Vector)));
    auto rgba = static_cast<unsigned char*>(malloc(limit * 4));
    unsigned* local = static_cast<unsigned*>(malloc(limit * sizeof(unsigned)));
    int result = map && used && positions && rgba && local ? 0 : -47;
    unsigned size = 0, n = 0, mapped = 0;
    auto flush = [&]() {
        partIndices = n;
        result = OBUpdateMeshAttributes(1, positions, size, local, n, 1, 0, rgba, 0);
        for (unsigned i = 0; i < mapped; ++i) map[used[i]] = 0;
        size = n = mapped = 0;
    };
    for (int i = 0; !result && i < indices; i += 3) {
        auto tri = triangles + i;
        unsigned a = outside(points[tri[0]]), b = outside(points[tri[1]]), c = outside(points[tri[2]]);
        if (a & b & c) continue;
        ClipVertex polygon[9];
        for (int j = 0; j < 3; ++j) {
            unsigned index = tri[j];
            polygon[j].source = int(index);
            polygon[j].p = points[index];
            for (int k = 0; k < 4; ++k) polygon[j].color[k] = colors[4 * index + k];
        }
        int count = clipTriangle(polygon, a | b | c);
        if (count < 3) continue;
        if (n + 3 * (count - 2) > limit) {
            flush();
            if (result) break;
        }
        unsigned fan[9];
        for (int j = 0; j < count; ++j) {
            const auto& v = polygon[j];
            if (v.source >= 0 && map[v.source]) {
                fan[j] = map[v.source] - 1;
                continue;
            }
            if (v.source >= 0) {
                used[mapped++] = v.source;
                map[v.source] = size + 1;
            }
            positions[size] = v.p;
            for (int k = 0; k < 4; ++k)
                rgba[4 * size + k] = static_cast<unsigned char>(v.color[k] + .5f);
            fan[j] = size++;
        }
        for (int j = 2; j < count; ++j) {
            local[n++] = fan[0];
            local[n++] = fan[j - 1];
            local[n++] = fan[j];
        }
    }
    if (n && !result) flush();
    free(local);
    free(rgba);
    free(positions);
    free(used);
    free(map);
    return result;
}


struct Change {
    int slot, vertices, indices;
};
static_assert(sizeof(Change) == 3 * sizeof(int));

static int applyChanges(const Vector* points, const unsigned char* colors, int vertices,
                        const unsigned* triangles, int indices, const Change* changes,
                        int count, int reset) {
    // A frame can contain only a request to hide the transient brush.
    if (count <= 0 || !changes || vertices < 0 || indices < 0 ||
        (vertices && (!points || !colors)) || (indices && !triangles)) return -20;

    if (reset) {
        for (size_t i = 0; i < slotCount; ++i) hideParts(slots[i]);
    }
    for (int i = 0; i < count; ++i) {
        const Change& change = changes[i];
        if (change.slot < 0 || change.vertices < 0 || change.vertices > vertices ||
            change.indices < 0 || change.indices > indices || change.indices % 3 ||
            (!change.vertices != !change.indices)) return -49;
        if (!ensureSlot(change.slot)) return -50;
        if (change.indices) {
            int code = uploadParts(points, colors, change.vertices, triangles, change.indices);
            if (code) return code;
            points += change.vertices;
            colors += size_t(change.vertices) * 4;
            triangles += change.indices;
            vertices -= change.vertices;
            indices -= change.indices;
        }
        hideParts(*nextPart);
    }
    if (vertices || indices) return -51;
    static unsigned frames;
    if (reset) frames = 0;
    __android_log_print(ANDROID_LOG_DEBUG, "OBVolume",
                        "frame=%u changes=%d visibleIndices=%lld", ++frames, count, visibleIndices);
    return 0;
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
    if (code) __android_log_print(ANDROID_LOG_WARN, "OBVolume", "%s status=%d", step, code);
    return code;
}

static int upload(const Vector* points, const unsigned char* colors, int vertices,
                 const unsigned* triangles, int indices, const Change* changes, int count, int reset) {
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
        loaded = !code && manager->getSize() == 2;
    }
    int result = loaded ? applyChanges(points, colors, vertices, triangles, indices,
                                        changes, count, reset) : -24;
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
    const Change* changes;
    int count, reset;
};

extern "C" JNIEXPORT jint JNICALL
Java_com_unity3d_player_SpatialAdapterPlayerActivity_submitOnPlayerThread(JNIEnv*, jclass, jlong request) {
    const auto& data = *reinterpret_cast<const SketchRequest*>(request);
    return upload(data.points, data.colors, data.vertices, data.triangles, data.indices,
                  data.changes, data.count, data.reset);
}

extern "C" __attribute__((visibility("default")))
int OBUpdateSketch(const Vector* points, const unsigned char* colors, int vertices,
                 const unsigned* triangles, int indices, const Change* changes, int count, int reset) {
    JNIEnv* env = nullptr;
    if (!vm || !submit || vm->GetEnv(reinterpret_cast<void**>(&env), JNI_VERSION_1_6) != JNI_OK)
        return -30;
    SketchRequest request{points, colors, vertices, triangles, indices, changes, count, reset};
    int result = env->CallStaticIntMethod(activity, submit, reinterpret_cast<jlong>(&request));
    if (env->ExceptionCheck()) {
        env->ExceptionDescribe();
        env->ExceptionClear();
        return -31;
    }
    return result;
}
