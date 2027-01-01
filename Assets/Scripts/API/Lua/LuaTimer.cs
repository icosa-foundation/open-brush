// Copyright 2023 The Open Brush Authors
//
// Licensed under the Apache License, Version 2.0 (the "License");
// you may not use this file except in compliance with the License.
// You may obtain a copy of the License at
//
//      http://www.apache.org/licenses/LICENSE-2.0
//
// Unless required by applicable law or agreed to in writing, software
// distributed under the License is distributed on an "AS IS" BASIS,
// WITHOUT WARRANTIES OR CONDITIONS OF ANY KIND, either express or implied.
// See the License for the specific language governing permissions and
// limitations under the License.

using MoonSharp.Interpreter;
using UnityEngine;

namespace TiltBrush
{
    internal sealed class LuaTimer
    {
        internal const string TriggerOwner = "OpenBrush.TriggerTimerOwner";
        internal readonly Closure Callback;
        internal readonly bool OneShot;
        internal bool Cancelled;
        internal bool IsTrigger => m_Parameters != null;

        private readonly DynValue m_Parameters;
        private readonly float m_Interval;
        private float m_NextCall;
        private int m_Remaining;

        internal LuaTimer(Closure callback, float interval, float delay, int repeats, bool oneShot)
        {
            Callback = callback;
            OneShot = oneShot;
            m_Interval = interval;
            m_NextCall = Time.time + delay;
            m_Remaining = repeats;
            var script = callback.OwnerScript;
            if (script.Registry.Get(TriggerOwner).Boolean)
            {
                // Multiple actions can share this VM, but each gets its own Parameters table.
                m_Parameters = script.Globals.Get(LuaNames.Parameters);
            }
        }

        internal void Tick(float now)
        {
            if (Cancelled || now < m_NextCall) { return; }
            m_NextCall = now + m_Interval;
            if (m_Remaining != -1 && --m_Remaining <= 0) { Cancelled = true; }
            if (IsTrigger) { LuaManager.CallWithParameters(Callback, m_Parameters); }
            else { Callback.Call(); }
        }
    }
}
