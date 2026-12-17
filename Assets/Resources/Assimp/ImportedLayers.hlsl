// Copyright 2026 The Open Brush Authors. Licensed under the Apache License, Version 2.0.
// Included after Varyings, MapUv and Combine. Indexed metadata avoids a fixed layer-count uniform array.
TEXTURE2D_ARRAY(_ColorLayerImages);
TEXTURE2D_ARRAY(_DataLayerImages);
TEXTURE2D(_LayerMetadata);
float4 LayerMeta(int layer,int row) {
    int index=layer*6+row, width=(int)_LayerMetadataWidth;
    return LOAD_TEXTURE2D(_LayerMetadata,int2(index%width,index/width));
}
float2 LayerUv(Varyings i,int layer) {
    float4 r0=LayerMeta(layer,0),r1=LayerMeta(layer,1),axis=LayerMeta(layer,2);
    return MapUv(i,r0.w,r0,r1,float4(r1.w,axis.xyz));
}
int WrapTexel(int coordinate,int size,int mode) {
    if(mode==1 || mode==3) return clamp(coordinate,0,size-1);
    int period=mode==2?size*2:size;
    int value=((coordinate%period)+period)%period;
    return mode==2 && value>=size?period-1-value:value;
}
float4 LayerTexel(int2 coordinate,int level,int slice,bool color,int2 size,int2 wrap) {
    coordinate=int2(WrapTexel(coordinate.x,size.x,wrap.x),WrapTexel(coordinate.y,size.y,wrap.y));
    if(color) return LOAD_TEXTURE2D_ARRAY_LOD(_ColorLayerImages,coordinate,slice,level);
    return LOAD_TEXTURE2D_ARRAY_LOD(_DataLayerImages,coordinate,slice,level);
}
float4 SampleLayerMip(float2 uv,int mip,int slice,bool color,int2 dimensions,int2 wrap,bool pointSampling) {
    int2 size=max(dimensions>>mip,1);
    float2 position=uv*size;
    if(pointSampling) return LayerTexel((int2)floor(position),mip,slice,color,size,wrap);
    position-=0.5;int2 p=(int2)floor(position);float2 f=frac(position);
    return lerp(lerp(LayerTexel(p,mip,slice,color,size,wrap),LayerTexel(p+int2(1,0),mip,slice,color,size,wrap),f.x),
        lerp(LayerTexel(p+int2(0,1),mip,slice,color,size,wrap),LayerTexel(p+1,mip,slice,color,size,wrap),f.x),f.y);
}
float4 ReadLayer(Varyings i,int layer,out float weight,out float operation) {
    float4 options=LayerMeta(layer,3),image=LayerMeta(layer,4),flags=LayerMeta(layer,2);
    float2 uv=LayerUv(i,layer);bool color=image.y>0.5;
    uint width,height,slices,levels;
    if(color) _ColorLayerImages.GetDimensions(0,width,height,slices,levels);
    else _DataLayerImages.GetDimensions(0,width,height,slices,levels);
    float2 dx=ddx(uv)*float2(width,height),dy=ddy(uv)*float2(width,height);
    float lod=image.w>0.5?clamp(0.5*log2(max(max(dot(dx,dx),dot(dy,dy)),0.000001)),0,(float)levels-1):0;
    bool trilinear=image.z>1.5;int level=trilinear?(int)floor(lod):(int)floor(lod+0.5);
    float4 value=SampleLayerMip(uv,level,(int)image.x,color,int2(width,height),(int2)options.xy,image.z<0.5);
    if(trilinear) value=lerp(value,SampleLayerMip(uv,min(level+1,(int)levels-1),(int)image.x,color,int2(width,height),(int2)options.xy,false),frac(lod));
    int bits=(int)flags.w;
    if((bits&1)!=0) value=1-value;
    if((bits&4)!=0) value.a=1;
    bool outside=(options.x>2.5 && (uv.x<0 || uv.x>1)) || (options.y>2.5 && (uv.y<0 || uv.y>1));
    weight=outside?0:options.z;operation=options.w;return value;
}
float4 ApplyLayers(float4 value,Varyings i,int start,int count,bool coverage) {
    [loop] for(int layer=0;layer<count;layer++) {
        float weight,operation;
        float4 color=ReadLayer(i,start+layer,weight,operation);
        float alpha=value.a*lerp(1,color.a,weight);
        value=Combine(value,color,weight,operation);
        if(coverage) value.a=alpha;
    }
    return value;
}
