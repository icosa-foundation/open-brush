using MoonSharp.Interpreter;
using UnityEngine;
namespace TiltBrush
{
    [LuaDocsDescription("Represents the user's wand (the controller that isn't the brush controller)")]
    [MoonSharpUserData]
    public static class WandApiWrapper
    {
        [LuaDocsDescription("The 3D position of the Wand Controller")]
        [LuaSafe]
        public static Vector3 position => LuaManager.Instance.GetPastWandPos(0);

        [LuaDocsDescription("The 3D orientation of the Wand")]
        [LuaSafe]
        public static Quaternion rotation => LuaManager.Instance.GetPastWandRot(0);

        [LuaDocsDescription("The vector representing the forward direction of the wand controller")]
        [LuaSafe]
        public static Vector3 direction => LuaManager.Instance.GetPastWandRot(0) * Vector3.forward;

        [LuaDocsDescription("How far the trigger on the wand contrller is pressed in")]
        [LuaSafe]
        public static float pressure => InputManager.Wand.GetTriggerValue();

        [LuaDocsDescription("How fast the wand controller is currently moving")]
        [LuaSafe]
        public static Vector3 speed => InputManager.Wand.m_Velocity;

        [LuaDocsDescription("Check whether the wand trigger is currently pressed")]
        [LuaSafe]
        public static bool triggerIsPressed => InputManager.Wand.IsTrigger();

        [LuaDocsDescription("Check whether the wand trigger was pressed during the current frame")]
        [LuaSafe]
        public static bool triggerPressedThisFrame => InputManager.Wand.IsTriggerDown();

        [LuaDocsDescription("Check whether the wand trigger was released during the current frame")]
        [LuaSafe]
        public static bool triggerReleasedThisFrame => InputManager.Wand.BecameInactiveThisFrame;

        [LuaDocsDescription("Time in seconds since the wand trigger was last pressed")]
        [LuaSafe]
        public static float timeSincePressed => Time.realtimeSinceStartup - InputManager.Wand.TimeBecameActive;

        [LuaDocsDescription("Time in seconds since the wand trigger was last released")]
        [LuaSafe]
        public static float timeSinceReleased => Time.realtimeSinceStartup - InputManager.Wand.TimeBecameInactive;

        [LuaDocsDescription("The distance moved by the wand")]
        [LuaSafe]
        public static float distanceMoved => InputManager.Wand.DistanceMoved_CS;

        [LuaDocsDescription("The distance drawn by the wand (i.e. distance since the trigger was last pressed)")]
        [LuaSafe]
        public static float distanceDrawn => InputManager.Wand.DistanceDrawn_CS;

        [LuaDocsDescription("Clears the history and sets it's size")]
        [LuaDocsExample("Wand.ResizeHistory(100)")]
        [LuaDocsParameter("size", "The size of the history buffer")]
        public static void ResizeHistory(int size) => LuaManager.Instance.ResizeWandBuffer(size);

        [LuaDocsDescription("Sets the size of the history. Only clears it if the size has changed")]
        [LuaDocsExample("Wand.SetHistorySize(100)")]
        [LuaDocsParameter("size", "The size of the history buffer")]
        public static void SetHistorySize(int size) => LuaManager.Instance.SetWandBufferSize(size);

        [LuaDocsDescription("Recalls previous positions of the Wand from the history buffer")]
        [LuaDocsExample("myPosition = Wand.PastPosition(5)")]
        [LuaDocsParameter("back", "How far back in the history to get the position from")]
        [LuaSafe]
        public static Vector3 PastPosition(int back) => LuaManager.Instance.GetPastWandPos(back);

        [LuaDocsDescription("Recalls previous orientations of the Wand from the history buffer")]
        [LuaDocsExample("myRotation = Wand.PastRotation(5)")]
        [LuaDocsParameter("back", "How far back in the history to get the rotation from")]
        [LuaSafe]
        public static Quaternion PastRotation(int back) => LuaManager.Instance.GetPastWandRot(back);
    }
}
