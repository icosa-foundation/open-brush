// Copyright 2020 The Tilt Brush Authors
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
using Newtonsoft.Json;
using Newtonsoft.Json.Serialization;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json.Linq;
using UnityEngine;
using UnityEngine.Networking;

namespace TiltBrush
{

    /// Class that assists in getting an IcosaRawAsset from an Icosa Gallery instance.
    public class AssetGetter
    {
        private bool m_Ready;
        private string m_URI;
        private IcosaRawAsset m_Asset;
        private JsonSerializer m_JsonSerializer;
        private JObject m_ListerJson;

        /// Converts a property from snake case to camel case.
        public class SnakeToCamelPropertyNameContractResolver : DefaultContractResolver
        {

            protected override JsonProperty CreateProperty(MemberInfo member,
                                                           MemberSerialization memberSerialization)
            {
                JsonProperty jsonProperty = base.CreateProperty(member, memberSerialization);
                jsonProperty.PropertyName = SnakeToCamelCase(jsonProperty.PropertyName);
                return jsonProperty;
            }

            string SnakeToCamelCase(string s)
            {
                int index = s.IndexOf("_");
                while (index != -1)
                {
                    string toHere = s.Substring(0, index);
                    string upper = s.Substring(index + 1, 1);
                    string theRest = s.Substring(index + 2);

                    s = toHere + upper.ToUpper() + theRest;
                    index = s.IndexOf("_");
                }
                return s;
            }
        }

        public string ErrorMessage { get; private set; }

        public bool IsCanceled
        {
            get;
            set;
        }

        public bool IsReady
        {
            get { return m_Ready; }
        }

        public IcosaRawAsset Asset
        {
            get { return m_Asset; }
        }

        public string Reason { get; }

        public AssetGetter(string uri, string assetId, VrAssetFormat[] assetTypes,
                           string reason)
        {
            m_URI = uri;
            m_Asset = new IcosaRawAsset(assetId, assetTypes);
            m_JsonSerializer = new JsonSerializer();
            m_JsonSerializer.ContractResolver = new SnakeToCamelPropertyNameContractResolver();
            Reason = reason;
        }

        // Initiates the contact with Icosa
        public IEnumerator<Null> GetAssetCoroutine()
        {
            if (!m_URI.StartsWith(VrAssetService.m_Instance.IcosaApiRoot))
            {
                m_Asset.SetRootElement(UnityWebRequest.EscapeURL(m_URI), m_URI);
            }
            else
            {
                m_Ready = false;
                JObject json = App.IcosaAssetCatalog.GetJsonForAsset(m_Asset.Id);
                if (json == null)
                {
                    // Usually implies we are loading a model not via a list query
                    // i.e. from a reference in a saved sketch file
                    Debug.LogWarning($"AssetGetter: No JSON found for {m_Asset.Id}. Making additional request.");

                    WebRequest initialRequest = new WebRequest(m_URI);
                    using (var cr = initialRequest.SendAsync().AsIeNull())
                    {
                        while (!initialRequest.Done)
                        {
                            try
                            {
                                cr.MoveNext();
                            }
                            catch (VrAssetServiceException e)
                            {
                                Debug.LogException(e);
                                ErrorMessage = e.Message;
                                IsCanceled = true;
                                yield break;
                            }
                            yield return cr.Current;
                        }
                    }

                    // Deserialize request string in to an Asset class.
                    Future<JObject> f = new Future<JObject>(() => JObject.Parse(initialRequest.Result));
                    while (!f.TryGetResult(out json)) { yield return null; }
                }

                if (json.Count == 0)
                {
                    Debug.LogErrorFormat("Failed to deserialize response for {0}", m_URI);
                    ErrorMessage = "Invalid gallery asset metadata";
                    IsCanceled = true;
                    yield break;
                }

                if (!IcosaAssetCatalog.TryGetDownloadFormat(
                    json, m_Asset.DesiredTypes, out JToken format,
                    out VrAssetFormat selectedType, out string formatType))
                {
                    format = null;
                }

                if (format != null)
                {
                    m_Asset.SelectedFormat = selectedType;
                    App.IcosaAssetCatalog.OnDownloadFormatSelected(m_Asset);
                    string internalRootFilePath = GetElementPath(format["root"]);
                    if (string.IsNullOrEmpty(internalRootFilePath))
                    {
                        Debug.LogWarning($"Can't download {m_Asset.Id}: root file has no usable path.");
                        IsCanceled = true;
                        yield break;
                    }
                    // If we successfully get a gltf2 format file, internally change the extension to
                    // "gltf2" so that the cache knows that it is a gltf2 file.
                    if (selectedType == VrAssetFormat.GLTF2)
                    {
                        internalRootFilePath = Path.ChangeExtension(internalRootFilePath, "gltf2");
                    }

                    if (selectedType == VrAssetFormat.IMM)
                        internalRootFilePath = Path.ChangeExtension(internalRootFilePath, "imm");

                    // Get root element info.
                    m_Asset.SetRootElement(
                        internalRootFilePath,
                        format["root"]?["url"].ToString());

                    // Get all resource infos.  There may be zero.
                    foreach (var r in format["resources"] ?? new JArray())
                    {
                        string path = GetElementPath(r);
                        if (string.IsNullOrEmpty(path))
                        {
                            Debug.LogWarning($"Can't download {m_Asset.Id}: resource has no usable path.");
                            IsCanceled = true;
                            yield break;
                        }
                        m_Asset.AddResourceElement(path, r["url"].ToString());

                        // The root element should be the only gltf file.
                        Debug.Assert(!path.EndsWith(".gltf") && !path.EndsWith(".gltf2"),
                            string.Format("Found extra gltf resource: {0}", path));
                    }
                }
                else
                {
                    string formatInfo = formatType != null ? $" in {formatType} format" : " - no suitable format found";
                    Debug.LogWarning($"Can't download {m_Asset.Id}{formatInfo}.");
                    ErrorMessage = $"No supported reference file{formatInfo}";
                    IsCanceled = true;
                    yield break;
                }
            }

            // Download root asset and all resources in parallel.
            var rootRequest = new WebRequest(m_Asset.RootDataURL);
            var resourceRequests = new List<(IcosaRawAsset.ElementInfo element, WebRequest request)>();

            // Start root download
            var rootEnumerator = rootRequest.SendAssetAsync().AsIeNull();

            // Start all resource downloads
            foreach (var e in m_Asset.ResourceElements)
            {
                var resourceRequest = new WebRequest(e.dataURL);
                resourceRequests.Add((e, resourceRequest));
            }

            var resourceEnumerators = resourceRequests.Select(r => r.request.SendAssetAsync().AsIeNull()).ToList();

            // Wait for all downloads to complete
            while (!rootRequest.Done || resourceRequests.Any(r => !r.request.Done))
            {
                try
                {
                    if (!rootRequest.Done)
                    {
                        rootEnumerator.MoveNext();
                    }

                    for (int i = 0; i < resourceEnumerators.Count; i++)
                    {
                        if (!resourceRequests[i].request.Done)
                        {
                            resourceEnumerators[i].MoveNext();
                        }
                    }
                }
                catch (VrAssetServiceException e)
                {
                    Debug.LogErrorFormat("Error downloading {0}\n{1}", m_Asset.Id, e);
                    ErrorMessage = e.Message;
                    IsCanceled = true;
                    yield break;
                }
                yield return null;
            }

            // All downloads complete - copy bytes
            m_Asset.CopyBytesToRootElement(rootRequest.ResultBytes);

            foreach (var (element, request) in resourceRequests)
            {
                element.assetBytes = request.ResultBytes;
            }

            m_Ready = true;
        }

        private static string GetElementPath(JToken element)
        {
            string path = (string)element?["relativePath"];
            if (!string.IsNullOrEmpty(path)) { return path; }
            // Some archived Poly formats omit relativePath on both roots and resources.
            // Use only the URL's final path component, without its query or fragment.
            if (!Uri.TryCreate((string)element?["url"], UriKind.Absolute, out var uri)) { return null; }
            path = Uri.UnescapeDataString(Path.GetFileName(uri.AbsolutePath));
            if (path == "." || path == ".." || path.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0) { return null; }
            return path;
        }
    }

} // namespace TiltBrush
