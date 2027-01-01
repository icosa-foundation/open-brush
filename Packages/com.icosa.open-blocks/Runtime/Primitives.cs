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

using com.google.apps.peltzer.client.model.util;
using System;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace com.google.apps.peltzer.client.model.core
{

    /// <summary>
    ///   Helper methods that generate MMeshes for geometric primitives.
    /// </summary>
    public class Primitives
    {
        private static readonly int[,] CUBE_POINTS = {
      { 0, 4, 6, 2 },  // left
      { 1, 3, 7, 5 },  // right
      { 0, 1, 5, 4 },  // bottom
      { 2, 6, 7, 3 },  // top
      { 0, 2, 3, 1},   // front
      { 4, 5, 7, 6}};  // back

        /// <summary>
        ///   Create an axis-aligned box.
        /// </summary>
        /// <param name="id">Id for the mesh.</param>
        /// <param name="center">Center of the box.</param>
        /// <param name="scale">Scale of box.</param>
        /// <param name="materialId">Material id for the mesh.</param>
        /// <returns>An MMesh that renders a box.</returns>
        public static MMesh AxisAlignedBox(
          int id, Vector3 center, Vector3 scale, int materialId)
        {
            FaceProperties faceProperties = new FaceProperties(materialId);

            List<Vertex> corners = new List<Vertex>(8);

            // First make the vertices.  Use the first 3 binary bits of an int
            // for the direction on each axis.
            for (int i = 0; i < /* Corners in a cube. */ 8; i++)
            {
                float x = (i & 1) == 0 ? -1 : 1;
                float y = (i & 2) == 0 ? -1 : 1;
                float z = (i & 4) == 0 ? -1 : 1;
                corners.Add(new Vertex(i, new Vector3(x, y, z)));
            }

            corners = new List<Vertex>(Math3d.ScaleVertices(corners, scale));
            Dictionary<int, Vertex> vertices = corners.ToDictionary(c => c.id);
            // Create the faces based on our template.
            List<Face> faces = new List<Face>();
            for (int i = 0; i < /* Faces in a cube. */ 6; i++)
            {
                List<int> verts = new List<int>();
                for (int j = 0; j < /* Verts per face (i.e. rectangle). */ 4; j++)
                {
                    verts.Add(CUBE_POINTS[i, j]);
                }
                faces.Add(new Face(i, verts.AsReadOnly(), vertices, faceProperties));
            }
            return new MMesh(id, center, Quaternion.identity, vertices, faces.ToDictionary(f => f.id));
        }
    }
}
