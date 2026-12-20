using System.Collections.Generic;
using MoonSharp.Interpreter;

namespace TiltBrush
{
    [LuaDocsDescription("Sound widgets in a sketch, layer or group")]
    [MoonSharpUserData]
    public class SoundListApiWrapper
    {
        internal readonly List<SoundClipWidget> _Sounds;

        internal SoundListApiWrapper(List<SoundClipWidget> sounds) => _Sounds = sounds;

        [LuaDocsDescription("Returns the sound at the specified index")]
        public SoundApiWrapper this[int index] => new(Utils.WrappedIndexerGet(() => _Sounds[index]));

        [LuaDocsDescription("The number of sounds")]
        public int count => _Sounds.Count;

        [LuaDocsDescription("Returns the last sound in this list")]
        public SoundApiWrapper last => count == 0 ? null : new SoundApiWrapper(_Sounds[^1]);

        [LuaDocsDescription("Returns the most recently selected sound in the sketch")]
        public SoundApiWrapper lastSelected => SelectionManager.m_Instance.LastSelectedSound is { } sound && sound != null
            ? new SoundApiWrapper(sound) : null;
    }
}
