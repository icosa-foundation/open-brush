// SPDX-License-Identifier: Apache-2.0
// Isolated one-shot x64 worker. C ABI is pinned to MediaPipe Tasks 0.10.30.
// No web client, image output, persistent service, or dependency on Python.
using System;
using System.IO;
using System.Linq;
using System.Drawing;
using System.Drawing.Imaging;
using System.Drawing.Drawing2D;
using System.Collections.Generic;
using System.Runtime.InteropServices;
using System.Web.Script.Serialization;

internal static class RigPhotoReader
{
    const string MP="libmediapipe.dll";
    // The last byte before the callback is padding for hands and false for segmentation in pose.
    [StructLayout(LayoutKind.Sequential)]
    struct Options {
        public IntPtr bytes;
        public uint size;
        [MarshalAs(UnmanagedType.LPStr)] public string model;
        public int mode, count;
        public float detection, presence, tracking;
        public int segmentation;
        public IntPtr callback;
    }
    [StructLayout(LayoutKind.Sequential)] struct Items {public IntPtr data; public uint count;}
    [StructLayout(LayoutKind.Sequential)] struct Result {public Items classes, image, world;}
    [StructLayout(LayoutKind.Sequential)] struct Category {public int index; public float score; public IntPtr name,display;}
    [StructLayout(LayoutKind.Sequential)] struct Point3 {
        public float x,y,z; public byte visible; public float confidence; public byte present; public float presence; public IntPtr name;
    }
    [DllImport(MP)] static extern int MpImageCreateFromUint8Data(int fmt,int width,int height,byte[] rgb,int length,out IntPtr img);
    [DllImport(MP)] static extern void MpImageFree(IntPtr img);
    [DllImport(MP)] static extern int MpPoseLandmarkerCreate(ref Options opt,out IntPtr handle,out IntPtr err);
    [DllImport(MP)] static extern int MpHandLandmarkerCreate(ref Options opt,out IntPtr handle,out IntPtr err);
    [DllImport(MP)] static extern int MpPoseLandmarkerDetectImage(IntPtr handle,IntPtr img,IntPtr proc,out Result r,out IntPtr err);
    [DllImport(MP)] static extern int MpHandLandmarkerDetectImage(IntPtr handle,IntPtr img,IntPtr proc,out Result r,out IntPtr err);
    [DllImport(MP)] static extern void MpPoseLandmarkerCloseResult(ref Result r);
    [DllImport(MP)] static extern void MpHandLandmarkerCloseResult(ref Result r);
    [DllImport(MP)] static extern int MpPoseLandmarkerClose(IntPtr handle,out IntPtr err);
    [DllImport(MP)] static extern int MpHandLandmarkerClose(IntPtr handle,out IntPtr err);

    static T Read<T>(Items list,int i) where T:struct {
        if(i<0||i>=list.count||list.data==IntPtr.Zero)throw new InvalidDataException();
        return (T)Marshal.PtrToStructure(IntPtr.Add(list.data,i*Marshal.SizeOf(typeof(T))),typeof(T));
    }
    static IntPtr Create(bool hands){
        var o=new Options{model=hands?"hand_landmarker.task":"pose_landmarker_full.task",
            count=hands?2:1,mode=1,detection=hands?.38f:.46f,presence=.45f,tracking=.5f};
        IntPtr h,error;
        int code=hands?MpHandLandmarkerCreate(ref o,out h,out error):MpPoseLandmarkerCreate(ref o,out h,out error);
        if(code!=0||h==IntPtr.Zero)throw new InvalidOperationException("model "+code);
        return h;
    }
    public sealed class Detection {
        public string side;
        public float[][] points;
    }
    static List<Detection> Detect(Image photo, Rectangle region, IntPtr task, bool hands) {
        double scale=Math.Min(hands?2.5:1.0, (hands?1184.0:1536.0)/Math.Max(region.Width,region.Height));
        int w=Math.Max(1,(int)Math.Round(region.Width*scale)),h=Math.Max(1,(int)Math.Round(region.Height*scale));
        byte[] rgb=new byte[w*h*3];
        using(var bmp=new Bitmap(w,h,PixelFormat.Format24bppRgb)){
            using(var g=Graphics.FromImage(bmp)){
                g.InterpolationMode=InterpolationMode.HighQualityBilinear;
                g.Clear(Color.FromArgb(120,120,120));
                g.DrawImage(photo,new Rectangle(0,0,w,h),region,GraphicsUnit.Pixel);
            }
            var bits=bmp.LockBits(new Rectangle(0,0,w,h),ImageLockMode.ReadOnly,bmp.PixelFormat);
            for(int y=0;y<h;y++)Marshal.Copy(IntPtr.Add(bits.Scan0,y*bits.Stride),rgb,y*w*3,w*3);
            bmp.UnlockBits(bits);
        }
        for(int i=0;i<rgb.Length;i+=3){byte b=rgb[i];rgb[i]=rgb[i+2];rgb[i+2]=b;}
        IntPtr image,err;
        if(MpImageCreateFromUint8Data(1,w,h,rgb,rgb.Length,out image)!=0)throw new InvalidDataException("pixels");
        var values=new List<Detection>();
        try{
            Result r;
            int code=hands?MpHandLandmarkerDetectImage(task,image,IntPtr.Zero,out r,out err):
                MpPoseLandmarkerDetectImage(task,image,IntPtr.Zero,out r,out err);
            if(code!=0)throw new InvalidDataException("detect "+code);
            try{
                for(int k=0;k<r.world.count&&k<2;k++){
                    var p=Read<Items>(r.world,k);var screen=Read<Items>(r.image,k);
                    if(p.count!=(hands?21:33)||screen.count!=p.count)continue;
                    var d=new Detection{points=new float[p.count][],side=""};
                    if(hands&&k<r.classes.count){
                        var categories=Read<Items>(r.classes,k);
                        if(categories.count>0)d.side=Marshal.PtrToStringAnsi(Read<Category>(categories,0).name);
                    }
                    for(int j=0;j<p.count;j++){
                        var a=Read<Point3>(p,j);var b=Read<Point3>(screen,j);
                        float x=region.X+b.x*region.Width,y=region.Y+b.y*region.Height;
                        float score=Math.Min(b.visible!=0?b.confidence:1f,b.present!=0?b.presence:1f);
                        if(x<0||x>photo.Width||y<0||y>photo.Height)score=0;
                        d.points[j]=new[]{a.x,-a.y,-a.z,score,x,y};
                    }
                    values.Add(d);
                }
            }finally{if(hands)MpHandLandmarkerCloseResult(ref r);else MpPoseLandmarkerCloseResult(ref r);}
        }finally{MpImageFree(image);GC.KeepAlive(rgb);}
        return values;
    }
    static double Distance(float[] a,float[] b){
        return Math.Sqrt(Math.Pow(a[4]-b[4],2)+Math.Pow(a[5]-b[5],2));
    }
    static object Run(Image img){
        var rect=new Rectangle(0,0,img.Width,img.Height);
        IntPtr err,body=Create(false);
        Detection person;
        try {person=Detect(img,rect,body,false).FirstOrDefault();}
        finally {MpPoseLandmarkerClose(body,out err);}
        var picked=new Detection[2];
        IntPtr hand=Create(true);
        try{
            var found=Detect(img,rect,hand,true);
            if(person!=null){
                var p=person.points;
                var radius=new double[2];
                for(int i=0;i<2;i++){
                    var wrist=p[15+i];
                    if(wrist[3]<.25f)continue;
                    double span=Math.Max(Distance(wrist,p[19+i]),Distance(wrist,p[17+i]));
                    double arm=Distance(wrist,p[13+i]);
                    double size=Math.Max(span*4.1,Math.Max(arm*1.7,Distance(p[11],p[12])*.8));
                    radius[i]=Math.Max(12,size*.27);
                    if(size<38||size>Math.Max(img.Width,img.Height)*1.25||found.Any(d=>Distance(wrist,d.points[0])<radius[i]*.6))continue;
                    int n=(int)size;
                    int x=(int)((wrist[4]+p[19+i][4]+p[17+i][4])/3);
                    int y=(int)((wrist[5]+p[19+i][5]+p[17+i][5])/3);
                    var box=Rectangle.Intersect(rect,new Rectangle(x-n/2,y-n/2,n,n));
                    if(box.Width>=32&&box.Height>=32)
                        foreach(var extra in Detect(img,box,hand,true))
                            if(!found.Any(d=>Distance(extra.points[0],d.points[0])<radius[i]*.45))found.Add(extra);
                }
                // Match by wrist in the original photo. This also handles crossed arms and selfies.
                var pairs=from d in found from i in new[]{0,1} where radius[i]>0
                          let ratio=Distance(d.points[0],p[15+i])/radius[i] where ratio<1
                          orderby ratio select new {d,i};
                foreach(var pair in pairs)if(picked[pair.i]==null&&!picked.Contains(pair.d))picked[pair.i]=pair.d;
            }else{
                foreach(var d in found){int i=d.side=="Left"?0:1;if(picked[i]==null)picked[i]=d;}
            }
        }finally{MpHandLandmarkerClose(hand,out err);}
        return new{body=person==null?null:person.points,left=picked[0]==null?null:picked[0].points,
            right=picked[1]==null?null:picked[1].points,width=img.Width,height=img.Height};
    }
    static int Main(string[] args){
        try{
            if(args.Length<1||new FileInfo(args[0]).Length>48L*1024*1024)return 2;
            Directory.SetCurrentDirectory(AppDomain.CurrentDomain.BaseDirectory);
            using(var img=Image.FromFile(args[0],false)){
                if(img.Width<48||img.Height<48||(long)img.Width*img.Height>64000000)return 2;
                if(img.PropertyIdList.Contains(0x112)){
                    int orientation=img.GetPropertyItem(0x112).Value[0];
                    int[] turns={0,0,4,2,6,5,1,7,3};
                    if(orientation<turns.Length)img.RotateFlip((RotateFlipType)turns[orientation]);
                }
                if(args.Length==2&&args[1]=="--thumb"){
                    using(var thumb=new Bitmap(192,192))
                    using(var stream=new MemoryStream()){
                        float scale=192f/Math.Max(img.Width,img.Height);
                        float w=scale*img.Width,h=scale*img.Height;
                        using(var g=Graphics.FromImage(thumb)){
                            g.Clear(Color.FromArgb(22,22,22));
                            g.InterpolationMode=InterpolationMode.HighQualityBilinear;
                            g.DrawImage(img,(192-w)/2,(192-h)/2,w,h);
                        }
                        thumb.Save(stream,ImageFormat.Jpeg);
                        Console.WriteLine(Convert.ToBase64String(stream.ToArray()));
                    }
                }else Console.WriteLine(new JavaScriptSerializer().Serialize(Run(img)));
                return 0;
            }
        }catch(Exception ex){Console.Error.WriteLine(ex.GetType().Name);return 3;}
    }
}
