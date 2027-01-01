using System.Collections.Generic;
using System.Linq;
using MoonSharp.Interpreter;
namespace TiltBrush
{
    [LuaDocsDescription("The list of available environments. (Don't create your own instances - use Sketch.environments)")]
    [MoonSharpUserData]
    public class EnvironmentListApiWrapper
    {
        [MoonSharpHidden]
        public List<Environment> _Environments;

        [LuaDocsDescription("Returns the last environment")]
        [LuaSafe]
        public EnvironmentApiWrapper last => new(_Environments[^1]);

        [LuaDocsDescription("Returns the current environment")]
        [LuaSafe]
        public EnvironmentApiWrapper current
        {
            get
            {
                return new EnvironmentApiWrapper(true);
            }
            [LuaSafe]
            set
            {
                SceneSettings.m_Instance.SetDesiredPreset(value._Environment);
            }
        }

        public EnvironmentListApiWrapper()
        {
            _Environments = new List<Environment>();
        }

        public EnvironmentListApiWrapper(List<Environment> environments)
        {
            _Environments = environments;
        }

        [LuaDocsDescription("Returns the environment at the given index")]
        [LuaSafe]
        public EnvironmentApiWrapper this[int index] => new(Utils.WrappedIndexerGet(() => _Environments[index]));

        [LuaDocsDescription("The number of available environments")]
        [LuaSafe]
        public int count => _Environments?.Count ?? 0;

        [LuaDocsDescription("Gets an Environment by name")]
        [LuaDocsExample(@"env = Sketch.environments:ByName(""Pistachio"")")]
        [LuaDocsParameter("name", "The name of the environment to get")]
        [LuaDocsReturnValue("The environment, or nil if no environment has that name")]

        [LuaSafe]
        public EnvironmentApiWrapper ByName(string name) => new(
            _Environments.FirstOrDefault(e => e.Description == name)
        );
    }

}