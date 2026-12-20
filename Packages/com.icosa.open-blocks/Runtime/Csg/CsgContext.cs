// Copyright 2020 The Blocks Authors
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

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEngine;

using com.google.apps.peltzer.client.model.util;

namespace com.google.apps.peltzer.client.model.csg
{
    /// <summary>
    ///   Context for CSG operations.  Unifies vertices.
    /// </summary>
    public class CsgContext
    {
        private readonly Dictionary<Vector3Int, List<CsgVertex>> cells = new();

        public CsgContext(Bounds bounds) { }

        public CsgVertex CreateOrGetVertexAt(Vector3 loc)
        {
            var key = Vector3Int.FloorToInt(loc / CsgMath.EPSILON);
            float nearest = CsgMath.EPSILON * CsgMath.EPSILON;
            CsgVertex match = null;
            for (int x = -1; x <= 1; x++)
                for (int y = -1; y <= 1; y++)
                    for (int z = -1; z <= 1; z++)
                    {
                        if (!cells.TryGetValue(key + new Vector3Int(x,y,z), out var candidates)) continue;
                        foreach (var vertex in candidates)
                        {
                            float distance = (loc - vertex.loc).sqrMagnitude;
                            if (distance < nearest) { nearest = distance; match = vertex; }
                        }
                    }
            if (match != null) return match;
            if (!cells.TryGetValue(key, out var bucket)) cells.Add(key, bucket = new List<CsgVertex>());
            var created = new CsgVertex(loc);
            bucket.Add(created);
            return created;
        }
    }
}
