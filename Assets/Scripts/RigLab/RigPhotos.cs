// SPDX-License-Identifier: Apache-2.0
using System;
using System.IO;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;
using Newtonsoft.Json.Linq;
using System.Collections;
using System.Threading.Tasks;
#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
using Process = System.Diagnostics.Process;
using ProcessStartInfo = System.Diagnostics.ProcessStartInfo;
#endif
namespace TiltBrush
{
    public sealed partial class RigLab
    {
#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
        static bool PhotoAvailable => File.Exists(PhotoReader);
#else
        static bool PhotoAvailable => false;
#endif
        const int Photos=9;
        bool recognizing;
        int photoRequest,previewCount;
        static string PhotoReader=>Path.GetFullPath(Path.Combine(Application.dataPath,"..","Support","RigPhoto","RigPhotoReader.exe"));
        static string ImageFolder=>
            App.ReferenceImagePath();

        // Only the selected file goes to the local CPU worker. The sketch stores the
        // resulting transforms, never a path, photograph or face/hand landmarks.
        static string RunPhoto(string exe,string file,bool thumbnail)
        {
#if (UNITY_EDITOR_WIN || (UNITY_STANDALONE_WIN && !UNITY_EDITOR))
            if(!File.Exists(exe))throw new FileNotFoundException("RigPhotoReader");
            if(file.IndexOf('"')>=0||!File.Exists(file))throw new InvalidDataException();
            var options=new ProcessStartInfo{
                FileName=exe,WorkingDirectory=Path.GetDirectoryName(exe),
                Arguments="\""+file+"\""+(thumbnail?" --thumb":""),
                CreateNoWindow=true,UseShellExecute=false,RedirectStandardOutput=true,RedirectStandardError=true
            };
            using var worker=Process.Start(options);
            var output=worker.StandardOutput.ReadToEndAsync();
            var errors=worker.StandardError.ReadToEndAsync();
            if(!worker.WaitForExit(25000)){
                try{worker.Kill();}catch(InvalidOperationException){}
                throw new TimeoutException();
            }
            if(!Task.WaitAll(new Task[]{output,errors},3000)||worker.ExitCode!=0||output.Result.Length>200000)
                throw new InvalidDataException();
            return output.Result.Trim();
#else
            throw new PlatformNotSupportedException();
#endif
        }
        void BrowsePhotos(){
            foreach(var photo in entries.Where(e=>e.group==Photos&&e.thumb))Destroy(photo.thumb);
            entries.Clear();
            entries.Add(new Entry{group=Photos,id="picker",en="Open file",zh="电脑选图"});
            var paths=new List<FileInfo>();
            foreach(string root in new[]{BookDir,ImageFolder}){
                if(!Directory.Exists(root))continue;
                paths.AddRange(new DirectoryInfo(root).EnumerateFiles().Where(f=>
                    new[]{".jpg",".jpeg",".png"}.Contains(f.Extension.ToLowerInvariant())&&
                    (f.Attributes&(FileAttributes.Hidden|FileAttributes.ReparsePoint|FileAttributes.Offline))==0));
            }
            foreach(var file in paths.OrderByDescending(f=>f.LastWriteTimeUtc).Take(1500)){
                var title=Path.GetFileNameWithoutExtension(file.Name);
                entries.Add(new Entry{group=Photos,id="photo"+entries.Count,path=file.FullName,en=title,zh=title});
            }
            if(entries.Count==1)BookNotice(RigText.Pick("Add JPG or PNG to Media Library / Images","把照片放进 Media Library / Images，或点电脑选图"));
        }
        IEnumerator PreviewPhoto(Entry e){
            e.error="loading";
            while(previewCount>=2)yield return null;
            if(!entries.Contains(e)){yield break;}
            if(!Enumerable.Range(0,PageSize).Any(i=>Card(i)==e)){e.error=null;yield break;}
            previewCount++;
            string exe=PhotoReader;
            var work=Task.Run(()=>RunPhoto(exe,e.path,true));
            while(!work.IsCompleted)yield return null;
            previewCount--;
            try{
                var output=work.GetAwaiter().GetResult();
                if(entries.Contains(e)){
                    byte[] jpg=Convert.FromBase64String(output);
                    var texture=new Texture2D(2,2,TextureFormat.RGB24,true){wrapMode=TextureWrapMode.Clamp};
                    if(!texture.LoadImage(jpg,true)){Destroy(texture);throw new InvalidDataException();}
                    e.thumb=texture;e.error=null;
                }
            }catch(Exception){e.error="unavailable";}
            revision++;
        }
        void BeginPhoto(string file){
            if(recognizing)return;
            RequireHuman();
            if(!new[]{".jpg",".jpeg",".png"}.Contains(Path.GetExtension(file).ToLowerInvariant()))
                throw new InvalidDataException("JPG / PNG");
            if(new FileInfo(file).Length>48L*1024*1024)throw new InvalidDataException("48 MB max");
            StartCoroutine(Recognize(file,rig,++photoRequest));
        }
        IEnumerator Recognize(string file,RigModel target,int request){
            recognizing=true;
            int part=target.part;
            var canvas=target.widget.transform.parent;
            string exe=PhotoReader;
            BookNotice(RigText.Pick("Reading pose locally…","正在本机识别照片…"));
            revision++;
            var work=Task.Run(()=>RunPhoto(exe,file,false));
            while(!work.IsCompleted)yield return null;
            recognizing=false;
            revision++;
            try{
                var data=JObject.Parse(work.GetAwaiter().GetResult());
                if(request!=photoRequest||target!=rig||!target.Live||target.part!=part||target.widget.transform.parent!=canvas){
                    BookNotice(RigText.Pick("Selection changed. Try again.","选择已变化，请重新识别"));
                }else{
                    var pose=target.human.Photo(data,out var hands,out bool body);
                    bool any=Enumerable.Range(0,Anatomy.Count).Any(i=>pose.mapped[i]&&Anatomy.Includes(i,part));
                    if(!any){
                        BookNotice(RigText.Pick("No matching pose. Try a clear single-person photo.","没识别到所选部位，请换一张清晰的单人照片"));
                    }else{
                        if(Posing)StopGesture(true);
                        Remember();
                        target.motionId=null;target.libraryMotion=pose;target.cursor=0;
                        target.SampleLibrary();target.ResetMotion();
                        var message=body?RigText.Pick("Body","身体"):RigText.Pick("Hand pose","手势");
                        message+=hands>0?RigText.Pick(" · Hands "+hands," · "+hands+" 只手"):RigText.Pick(" · No finger details"," · 未识别到手指细节");
                        BookNotice(message+RigText.Pick(" · Save frame to keep"," · 可存帧或撤销"));
                    }
                }
            }catch(Exception ex){
                Debug.LogWarning("[RigLab] Photo reader "+ex.GetType().Name);
                BookNotice(RigText.Pick("Cannot read photo. Check JPG/PNG and RigPhoto files.","照片读取失败，请检查图片和 RigPhoto 文件是否完整"));
            }
        }
    }
}
