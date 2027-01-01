using MoonSharp.Interpreter;
using UnityEngine;
namespace TiltBrush
{
    [LuaDocsDescription("The turtle can be used to draw strokes in a classic LOGO style for moving and turning in space")]
    [MoonSharpUserData]
    public static class TurtleApiWrapper
    {
        [LuaSafe]
        public static TrTransform transform => TrTransform.TR(position, rotation);

        [LuaDocsDescription("The current 3D position of the turtle")]
        [LuaSafe]
        public static Vector3 position => ApiManager.Instance.BrushPosition;

        [LuaDocsDescription("The current 3D orientation of the Turtle")]
        [LuaSafe]
        public static Quaternion rotation => ApiManager.Instance.BrushRotation;
        [LuaSafe]
        public static void MoveTo(Vector3 position) => ApiMethods.BrushMoveTo(position);
        [LuaSafe]
        public static void MoveBy(Vector3 amount) => ApiMethods.BrushMoveBy(amount);
        [LuaSafe]
        public static void Move(float amount) => ApiMethods.BrushMove(amount);
        [LuaSafe]
        public static void Draw(float amount) => ApiMethods.BrushDraw(amount);
        [LuaSafe]
        public static void DrawPolygon(int sides, float radius = 1, float angle = 0) => ApiMethods.DrawPolygon(sides, radius, angle);
        [LuaSafe]
        public static void DrawText(string text) => ApiMethods.Text(text);
        [LuaSafe]
        public static void DrawSvgPath(string svgPath) => ApiMethods.DrawSvgPath(svgPath);
        [LuaSafe]
        public static void DrawSvg(string svg) => ApiMethods.DrawSvg(svg);
        [LuaSafe]
        public static void TurnY(float angle) => ApiMethods.BrushYaw(angle);
        [LuaSafe]
        public static void TurnX(float angle) => ApiMethods.BrushPitch(angle);
        [LuaSafe]
        public static void TurnZ(float angle) => ApiMethods.BrushRoll(angle);
        [LuaSafe]
        public static void LookAt(Vector3 amount) => ApiMethods.BrushLookAt(amount);
        [LuaSafe]
        public static void LookForwards() => ApiMethods.BrushLookForwards();
        [LuaSafe]
        public static void LookUp() => ApiMethods.BrushLookUp();
        [LuaSafe]
        public static void LookDown() => ApiMethods.BrushLookDown();
        [LuaSafe]
        public static void LookLeft() => ApiMethods.BrushLookLeft();
        [LuaSafe]
        public static void LookRight() => ApiMethods.BrushLookRight();
        [LuaSafe]
        public static void LookBackwards() => ApiMethods.BrushLookBackwards();
        [LuaSafe]
        public static void HomeReset() => ApiMethods.BrushHome();
        [LuaSafe]
        public static void HomeSet() => ApiMethods.BrushSetHome();
        [LuaSafe]
        public static void TransformPush() => ApiMethods.BrushTransformPush();
        [LuaSafe]
        public static void TransformPop() => ApiMethods.BrushTransformPop();
    }
}
