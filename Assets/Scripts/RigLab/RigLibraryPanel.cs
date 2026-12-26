// SPDX-License-Identifier: Apache-2.0
namespace TiltBrush
{

    public sealed partial class RigLab
    {
        bool motionsTab;
        int lastPoseCategory = 3;
        static readonly int[] PoseGroups = { 1, 2, 3, 4, 5, 7, 8, 0 };
        static readonly int[] MotionGroups = { 6, 8, 0 };

        internal event System.Action LibraryChanged;
        internal bool ShowingMotions => motionsTab;
        private string m_CurrentCardId;

        private void UpdateCardSelection()
        {
            if (m_CurrentCardId == rig?.motionId) return;
            m_CurrentCardId = rig?.motionId;
            LibraryChanged?.Invoke();
        }

        internal void ShowLibraryTab(bool motions)
        {
            motionsTab = motions;
            ListGroup(motions ? 6 : lastPoseCategory);
        }

        internal void ChangeCategory(int step)
        {
            var choices = motionsTab ? MotionGroups : PoseGroups;
            int current = System.Array.IndexOf(choices, category);
            ListGroup(choices[(current + step + choices.Length) % choices.Length]);
        }

        internal void ChangePage(int step) => SetLibraryPage((page + step + Pages) % Pages);

        void SetLibraryPage(int index)
        {
            page = index;
            LibraryChanged?.Invoke();
        }

        internal void RunLibraryAction(System.Action action)
        {
            try { action(); }
            catch (System.Exception e)
            {
                BookNotice($"{RigText.Get("RIGLAB_POSE_LIBRARY_ERROR_PREFIX")}{e.Message}");
            }
        }

        internal int BodyRegion => rig?.part ?? 0;

        internal void SelectRegion(int region)
        {
            if (rig == null) BookNotice(RigText.Get("RIGLAB_NO_RIG"));
            else rig.part = region;
        }

        internal bool IsCurrentCard(Entry entry) => rig?.motionId == entry.id;

        internal string CardDescription(Entry entry) =>
            stars.Contains(entry.id) ? $"{entry.Name} ★" : entry.Name;
    }
}
