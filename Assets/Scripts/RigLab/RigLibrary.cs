// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Text;
namespace TiltBrush
{

    public sealed partial class RigLab
    {
        internal class Entry
        {
            public string id, author;
            public int group;
            public int[] src, icon;
            public string path;
            public string PreviewFile => $"{id}.png";
            public string SampleFile => $"{id}{(group == 6 ? ".glb" : ".bvh")}";
            public string Name => group < 7 ? RigText.Get($"RIGLAB_POSE_{id.ToUpperInvariant().Replace("-", "_")}")
                                             : Path.GetFileNameWithoutExtension(path);
            public Texture2D thumb;
            public MotionData cache;
            public string error;
        }
        bool bookOpen;
        internal const int PageSize = 6;
        internal int category = 3, page;
        readonly List<Entry> catalog = new List<Entry>();
        readonly List<Entry> entries = new List<Entry>();
        readonly HashSet<string> stars = new HashSet<string>();
        readonly Dictionary<string, Entry> samples = new Dictionary<string, Entry>();
        static string PreviewDir => Path.Combine(BookDir, "Previews");
        static string BookDir => Path.Combine(
            App.MediaLibraryPath(), "Rig Poses");
        static string FavoritesPath => Path.Combine(BookDir, "favorites.txt");
        static readonly string[] groups =
        {
                "RIGLAB_FAVORITES",
                "RIGLAB_SEATED",
                "RIGLAB_SPORTS",
                "RIGLAB_STANDING",
                "RIGLAB_DRAMA",
                "RIGLAB_COMBAT",
                "RIGLAB_MOTIONS",
                "RIGLAB_SAVED",
                "RIGLAB_IMPORTS"
        };
        static readonly string[] parts =
        {
                "RIGLAB_FULL",
                "RIGLAB_UPPER",
                "RIGLAB_LOWER",
                "RIGLAB_HANDS"
        };
        internal int Pages => Math.Max(1, (entries.Count + PageSize - 1) / PageSize);
        internal Entry Card(int i) => page * PageSize + i < entries.Count ? entries[page * PageSize + i] : null;
        internal string GroupName => RigText.Get(groups[category]);
        internal string PartName => RigText.Get(parts[rig?.part ?? 0]);
        internal bool Starred => rig?.motionId != null && stars.Contains(rig.motionId);

        internal string CurrentTitle => catalog.Find(e => e.id == rig?.motionId)?.Name ?? (rig?.HasAnimation == true ? RigText.Get("RIGLAB_MODEL_CLIP") : RigText.Get("RIGLAB_CHOOSE_A_POSE"));
        internal void BookNotice(string msg)
        {
            Notice(msg);
            if (NativePanels && ControllerConsoleScript.m_Instance) ControllerConsoleScript.m_Instance.AddNewLine(msg);
        }
        void SeedPoseLibrary()
        {
            if (!App.InitMediaLibraryPath() || !App.InitDirectoryAtPath(BookDir)) return;

            var archive = Resources.Load<TextAsset>("RigLab/Library");
            if (!archive)
            {
                Debug.LogWarning("[RigLab] Missing default pose library");
                return;
            }

            try
            {
                using var reader = new BinaryReader(new MemoryStream(archive.bytes, writable: false));
                int size = reader.ReadInt32();
                if (size < 0 || size > 1000000) throw new InvalidDataException("Invalid pose catalogue");
                var records = JArray.Parse(Encoding.UTF8.GetString(reader.ReadBytes(size))).ToObject<Entry[]>();
                long dataStart = reader.BaseStream.Position;
                foreach (var entry in records) samples.Add(entry.SampleFile, entry);

                byte[] ReadRange(int[] range)
                {
                    reader.BaseStream.Position = dataStart + range[0];
                    var bytes = reader.ReadBytes(range[1]);
                    if (bytes.Length != range[1]) throw new EndOfStreamException();
                    return bytes;
                }

                DefaultMediaSeeder.Seed(BookDir, samples.Keys.ToArray(), null,
                    App.kPlayerPrefSeededDefaultRigPoses, App.Instance.HasPlayedBefore,
                    name => ReadRange(samples[name].src));

                if (!App.InitDirectoryAtPath(PreviewDir)) return;
                var previews = records.Where(e => e.icon[1] > 0).ToDictionary(e => e.PreviewFile);
                DefaultMediaSeeder.Seed(PreviewDir, previews.Keys.ToArray(), null,
                    App.kPlayerPrefSeededDefaultRigPoses, App.Instance.HasPlayedBefore,
                    name => ReadRange(previews[name].icon));
            }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RigLab] Could not seed the pose library: {ex.Message}");
            }
            finally
            {
                Resources.UnloadAsset(archive);
            }
        }

        // Resolve saved IDs without opening a panel or changing its category.
        internal MotionData ResolveMotion(string id)
        {
            if (string.IsNullOrEmpty(id)) return null;
            var entry = samples.Values.FirstOrDefault(e => e.id == id);
            if (entry != null) entry.path = Path.Combine(BookDir, entry.SampleFile);
            else
            {
                if (!id.StartsWith("user/", StringComparison.Ordinal)) return null;
                var name = id.Substring(5);
                if (name.Length == 0 || name.IndexOfAny(new[] { '/', '\\', ':' }) >= 0 ||
                    name != Path.GetFileName(name)) return null;
                var extension = Path.GetExtension(name).ToLowerInvariant();
                if (extension is not (".bvh" or ".vrma" or ".vpd" or ".glb" or ".json")) return null;
                entry = new Entry { id = id, path = Path.Combine(BookDir, name) };
            }
            try { return File.Exists(entry.path) ? Decode(entry) : null; }
            catch (Exception ex)
            {
                Debug.LogWarning($"[RigLab] Cannot restore {id}: {ex.Message}");
                return null;
            }
        }

        internal void OpenBook()
        {
            try
            {
                if (rig == null && !NativePanels) Cycle(1);
                Directory.CreateDirectory(BookDir);
                foreach (var entry in catalog)
                    if (entry.thumb) Destroy(entry.thumb);
                catalog.Clear();
                recent.Clear();
                // Keep stable sample IDs for favourites and clips referenced by sketches.
                foreach (var sample in samples.Values)
                {
                    sample.path = Path.Combine(BookDir, sample.SampleFile);
                    sample.cache = null;
                    sample.error = null;
                    if (File.Exists(sample.path)) catalog.Add(sample);
                }
                foreach (string path in Directory.EnumerateFiles(BookDir).OrderByDescending(p => p).Take(2000))
                {
                    if (samples.ContainsKey(Path.GetFileName(path))) continue;
                    // Model-specific FK and wind presets belong to the bone tools.
                    if (path.EndsWith(".pose.json", StringComparison.OrdinalIgnoreCase)) continue;
                    string ext = Path.GetExtension(path).ToLowerInvariant();
                    if (!new[] { ".bvh", ".vrma", ".vpd", ".glb", ".json" }.Contains(ext)) continue;
                    catalog.Add(new Entry { id = "user/" + Path.GetFileName(path), group = ext == ".json" ? 7 : 8, path = path });
                }
                ListGroup(category, false);
            }
            catch (Exception e) { BookNotice(e.Message); }
        }
        internal void ListGroup(int index, bool reset = true)
        {
            category = (index + groups.Length) % groups.Length;
            if (NativePanels && category != 0 && category != 8)
            {
                motionsTab = category == 6;
                if (!motionsTab) lastPoseCategory = category;
            }
            entries.Clear();
            entries.AddRange(catalog.Where(e => category == 0
                ? stars.Contains(e.id) && (!NativePanels || e.group == 8 || (e.group == 6) == motionsTab)
                : e.group == category));
            SetLibraryPage(reset ? 0 : Mathf.Clamp(page, 0, Pages - 1));
        }
        static byte[] ReadLocal(string path)
        {
            using var stream = File.OpenRead(path);
            if (stream.Length > 32 * 1024 * 1024) throw new InvalidDataException("32 MB max");
            using var f = new BinaryReader(stream);
            return f.ReadBytes((int)stream.Length);
        }
        readonly Queue<Entry> recent = new Queue<Entry>();
        MotionData Decode(Entry e)
        {
            if (e.cache != null) return e.cache;
            var blob = ReadLocal(e.path);
            var m = RigMotionReader.Read(blob, Path.GetExtension(e.path));
            if (recent.Count >= 7) recent.Dequeue().cache = null;
            recent.Enqueue(e); e.cache = m;
            return m;
        }
        internal Texture2D Thumb(Entry e)
        {
            if (e == null || e.error != null) return null;
            if (e.thumb) return e.thumb;
            try
            {
                if (e.icon != null && e.icon[1] > 0)
                {
                    string preview = Path.Combine(PreviewDir, e.PreviewFile);
                    if (File.Exists(preview))
                    {
                        var bytes = ReadLocal(preview);
                        var texture = new Texture2D(2, 2, TextureFormat.RGBA32, true);
                        if (texture.LoadImage(bytes, true)) e.thumb = texture;
                        else Destroy(texture);
                    }
                }
                if (!e.thumb) e.thumb = Silhouette(Decode(e));
                e.thumb.wrapMode = TextureWrapMode.Clamp;
            }
            catch (Exception ex) { e.error = ex.Message; return null; }
            return e.thumb;
        }
        static Texture2D Silhouette(MotionData m)
        {
            var q = m.frames[m.frames.Length / 3];
            var pts = new List<(Vector2 a, Vector2 b, float w)>();
            Vector2 Project(Vector3 v) => new Vector2(-v.x + .37f * v.z, v.y - .12f * v.z);
            Vector3 Bone(Vector3 p, int k, Vector3 axis, float w)
            {
                var b = p + q[k] * axis;
                pts.Add((Project(p), Project(b), w)); return b;
            }
            var center = Vector3.zero; var up = Vector3.up;
            var top = Bone(Bone(Bone(center, 1, up * .24f, .105f), 2, up * .19f, .13f), 3, up * .12f, .14f);
            Bone(Bone(top, 4, up * .13f, .065f), 5, up * .08f, .108f);
            foreach (var side in new[] { 6, 29 })
            {
                var x = Vector3.right * (side == 6 ? 1 : -1);
                var shoulder = Bone(top, 3, x * .19f, .067f);
                Bone(Bone(Bone(shoulder, side + 1, x * .32f, .055f), side + 2, x * .27f, .046f), side + 3, x * .1f, .04f);
                var hip = Bone(center, 0, x * .1f, .085f);
                Bone(Bone(Bone(hip, side + 4, -up * .44f, .08f), side + 5, -up * .44f, .058f), side + 6, Vector3.forward * .17f, .052f);
            }
            var bounds = new Bounds(Vector3.zero, Vector3.zero);
            foreach (var t in pts) bounds.Encapsulate(t.b);
            var tex = new Texture2D(128, 128, TextureFormat.RGBA32, true);
            var pixels = new Color32[128 * 128];
            float scale = 105 / Mathf.Max(.2f, bounds.size.x, bounds.size.y);
            foreach (var t in pts)
            {
                Vector2 Map(Vector2 v) => (v - (Vector2)bounds.center) * scale + Vector2.one * 64;
                var a = Map(t.a); var b = Map(t.b);
                float w = t.w * scale;
                for (int y = Mathf.Max(0, (int)(Mathf.Min(a.y, b.y) - w)); y < Mathf.Min(128, Mathf.Max(a.y, b.y) + w + 1); y++)
                    for (int x = Mathf.Max(0, (int)(Mathf.Min(a.x, b.x) - w)); x < Mathf.Min(128, Mathf.Max(a.x, b.x) + w + 1); x++)
                        if (Segment(new Vector2(x, y), a, b) < w) pixels[y * 128 + x] = Color.white;
            }
            tex.SetPixels32(pixels); tex.Apply(true, true); return tex;
        }
        void RequireHuman()
        {
            if (rig == null || rig.human == null || !rig.human.Valid) throw new InvalidDataException(RigText.Get("RIGLAB_CHOOSE_A_HUMANOID_MODEL"));
        }
        internal void Choose(Entry e)
        {
            if (e == null) return;
            RequireHuman();
            var m = Decode(e);
            if (!Enumerable.Range(0, Anatomy.Count).Any(i => m.mapped[i] && Anatomy.Includes(i, rig.part)))
                throw new InvalidDataException(RigText.Get("RIGLAB_CHOOSE_ANOTHER_BODY_REGION"));
            rig.Playback.SelectMotion(rig, e.id, m, play: true);
            UpdateCardSelection();
        }
        internal void SaveCard()
        {
            RequireHuman();
            PauseForEdit();
            var data = rig.human.Capture();
            var path = Path.Combine(BookDir, DateTime.Now.ToString("yyyyMMdd-HHmmss-fff") + ".json");
            using (var f = new StreamWriter(new FileStream(path, FileMode.CreateNew), new UTF8Encoding(false))) f.Write(RigMotionReader.Save(data));
            OpenBook(); ListGroup(7);
            BookNotice(RigText.Get("RIGLAB_FRAME_SAVED_IN_MY_POSES"));
        }
        void ImportMotion(string path)
        {
            var raw = ReadLocal(path);
            var m = RigMotionReader.Read(raw, Path.GetExtension(path));
            string dest = Path.Combine(BookDir, Path.GetFileName(path));
            if (!string.Equals(path, dest, StringComparison.OrdinalIgnoreCase))
            {
                string stem = Path.GetFileNameWithoutExtension(path);
                for (int i = 2; File.Exists(dest); i++) dest = Path.Combine(BookDir, stem + "-" + i + Path.GetExtension(path));
                using var f = new FileStream(dest, FileMode.CreateNew); f.Write(raw, 0, raw.Length);
            }
            OpenBook();
            var e = catalog.First(x => string.Equals(x.path, dest, StringComparison.OrdinalIgnoreCase));
            ListGroup(e.group);
            SetLibraryPage(entries.IndexOf(e) / PageSize);
            if (rig != null) Choose(e);
        }
        internal void CycleRegion()
        {
            if (CanRetarget) rig.part = (rig.part + 1) % parts.Length;
        }

        internal void ResetPose()
        {
            if (rig == null) return;
            PauseForEdit();
            rig.ResetAll();
        }

        internal void MirrorPose()
        {
            RequireHuman();
            bool resume = rig.libraryMotion != null && rig.Running;
            PauseForEdit();
            var snapshot = rig.human.Capture();
            rig.mirror = !rig.mirror;
            rig.human.Apply(snapshot, 0, rig.part, true, rig.ground);
            rig.ResetMotion();
            if (resume) rig.Playback.ToggleRigPlayback();
        }

        internal void ToggleGround()
        {
            RequireHuman();
            bool resume = rig.libraryMotion != null && rig.Running;
            PauseForEdit();
            rig.ground = !rig.ground;
            if (rig.ground)
            {
                rig.human.Apply(rig.human.Capture(), 0, 2, false, true);
                rig.ResetMotion();
            }
            if (resume) rig.Playback.ToggleRigPlayback();
        }

        internal void ToggleFavorite()
        {
            if (rig?.motionId == null)
                throw new InvalidDataException(RigText.Get("RIGLAB_CHOOSE_A_CARD_FIRST"));
            if (!stars.Add(rig.motionId)) stars.Remove(rig.motionId);
            File.WriteAllLines(FavoritesPath, stars);
            if (category == 0) ListGroup(0, false);
            else LibraryChanged?.Invoke();
        }

        internal void RefreshImports()
        {
            OpenBook();
            ListGroup(8);
        }

        internal void ImportMotion() => PickFile(true);

        internal void StepFrame(int direction)
        {
            if (rig == null) return;
            float interval = rig.libraryMotion?.dt ?? 1f / 30;
            Seek((rig.cursor + direction * interval) / Mathf.Max(.001f, rig.Duration));
        }

        internal void BookAction(int id)
        {
            try
            {
                if (id >= 0 && id < PageSize) { Choose(Card(id)); return; }
                switch (id)
                {
                    case 6: ListGroup(category - 1); return;
                    case 7: ListGroup(category + 1); return;
                    case 8: ChangePage(-1); return;
                    case 9: ChangePage(1); return;
                    case 10: if (Posing) StopGesture(true); Cycle(1); BookNotice(rig == null ? RigText.Get("RIGLAB_NO_RIG") : Path.GetFileNameWithoutExtension(rig.file)); return;
                    case 11: ImportMotion(); return;
                    case 12: ListGroup(0); return;
                    case 13: RefreshImports(); return;
                    case 14: ListGroup(7); return;
                }
                if (rig == null) { if (!NativePanels) Cycle(1); if (rig == null) throw new InvalidDataException(RigText.Get("RIGLAB_ADD_A_MODEL_FIRST")); }
                switch (id)
                {
                    case 15: ToggleFavorite(); break;
                    case 16: SaveCard(); break;
                    case 17: CycleRegion(); break;
                    case 18: MirrorPose(); break;
                    case 19: ToggleGround(); break;
                    case 20: rig.Playback.ToggleRigPlayback(); break;
                    case 21: rig.Playback.ToggleRigLoop(); break;
                    case 22: ResetPose(); break;
                    case 24:
                        if (!rig.HasAnimation) throw new InvalidDataException(RigText.Get("RIGLAB_NO_EMBEDDED_CLIP"));
                        rig.Playback.PlayEmbedded();
                        break;
                    case 25: StepFrame(-1); break;
                    case 26: StepFrame(1); break;
                }
            }
            catch (Exception ex) { BookNotice(RigText.Get("RIGLAB_POSE_LIBRARY_ERROR_PREFIX") + ex.Message); }
        }
        internal float Progress => rig != null && rig.Duration > 0 ? rig.cursor / rig.Duration : 0;
        internal void Seek(float t) { if (rig != null && rig.Duration > 0) rig.Playback.ScrubRig(t); }
    }

}
