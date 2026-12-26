namespace Shone.Html5;

internal sealed partial class PageScript
{
    private const string BitmapBindings = """
          const bitmapInfo=new WeakMap(),offscreenElements=new WeakMap(),transferredCanvases=new WeakSet();
          function bitmapState(target){
            const item=bitmapInfo.get(target);
            if(!item)throw new DOMException('Image has been closed','InvalidStateError');
            return item;
          }
          function releaseBitmap(target){
            if(bitmapInfo.delete(target))host.closeBitmap.call(target);
          }
          function snapshotDimension(value){
            if(value===undefined)return 0;
            value=Math.trunc(+value);
            if(!Number.isFinite(value)||value<1||value>8192)throw new RangeError('Invalid bitmap dimension');
            return value;
          }
          function copyBitmap(target,source,options={},rect=null,transfer=false,type='',index=0){
            let width=0,height=0;
            if(source instanceof ImageData){
              width=source.width;height=source.height;type=source.colorSpace;
              if(!source.data.byteLength)throw new DOMException('Detached image data','InvalidStateError');
              source=byteView(source.data).toBase64();
            }else if(source instanceof HTMLCanvasElement)host.prepareCanvas(idOf(source));
            else if(source instanceof ImageBitmap||source instanceof VideoFrame)bitmapState(source);
            else if(!(source instanceof HTMLImageElement||source instanceof OffscreenCanvas||typeof source==='string'))
              throw new TypeError('Expected a canvas image source');
            const w=snapshotDimension(options?.resizeWidth),h=snapshotDimension(options?.resizeHeight);
            if(w*h>1048576)throw new RangeError('Bitmap size limit exceeded');
            const info=host.bitmapNew(target,source,width,height,type,index,!!rect,rect?.[0]??0,rect?.[1]??0,
              rect?.[2]??0,rect?.[3]??0,options?.imageOrientation==='flipY',w,h,transfer,options?.resizeQuality==='pixelated');
            if(!info)throw new DOMException('Cannot decode or read the requested image','InvalidStateError');
            const state={width:info[0],height:info[1],count:info[2],loops:info[3],timestamp:info[4],duration:info[5]||null};
            bitmapInfo.set(target,state);
            return target;
          }
          class ImageBitmap {
            constructor(){throw new TypeError('Illegal constructor')}
            get width(){return bitmapInfo.get(this)?.width??0}
            get height(){return bitmapInfo.get(this)?.height??0}
            close(){releaseBitmap(this)}
          }
          async function createImageBitmap(source,...args){
            let rect=null;
            if(args.length>=4){
              let [x,y,w,h]=args.splice(0,4).map(n=>n|0);
              if(!w||!h)throw new RangeError('Empty crop rectangle');
              if(w<0){x+=w;w=-w}
              if(h<0){y+=h;h=-h}
              if(x< -2147483648||y< -2147483648||w>2147483647||h>2147483647)throw new RangeError('Crop rectangle out of range');
              rect=[x,y,w,h];
            }else if(args.length>1)throw new TypeError('Expected four crop coordinates');
            if(source instanceof Blob)source=asBlob(source).bytes.toBase64();
            else if(typeof source==='string')throw new TypeError('Expected an image source');
            return copyBitmap(Object.create(ImageBitmap.prototype),source,args[0],rect);
          }
          class VideoFrame {
            constructor(source,init={}){
              if(source instanceof ArrayBuffer||ArrayBuffer.isView(source)){
                if(init.format!=='RGBA')throw new DOMException('Expected packed RGBA data','NotSupportedError');
                const bytes=byteView(source);
                source=new ImageData(new Uint8ClampedArray(bytes.buffer,bytes.byteOffset,bytes.byteLength),init.codedWidth,init.codedHeight);
              }else if(typeof source==='string')throw new TypeError('Expected an image source');
              const timestamp=Number(init.timestamp??source.timestamp),duration=init.duration??source.duration??null;
              if(!Number.isFinite(timestamp)||duration!==null&&(!Number.isFinite(+duration)||duration<0))
                throw new TypeError('Invalid video frame time');
              copyBitmap(this,source);
              Object.assign(bitmapState(this),{timestamp,duration});
            }
            get format(){return bitmapInfo.has(this)?'RGBA':null}
            get codedWidth(){return bitmapInfo.get(this)?.width??0}
            get codedHeight(){return bitmapInfo.get(this)?.height??0}
            get displayWidth(){return this.codedWidth}
            get displayHeight(){return this.codedHeight}
            get codedRect(){return bitmapInfo.has(this)?new DOMRect(0,0,this.codedWidth,this.codedHeight):null}
            get visibleRect(){return this.codedRect}
            get timestamp(){return bitmapState(this).timestamp}
            get duration(){return bitmapState(this).duration}
            allocationSize(options={}){
              const {width,height}=bitmapState(this);
              if(options.rect||options.layout||options.format&&options.format!=='RGBA')
                throw new DOMException('Only packed RGBA frames are supported','NotSupportedError');
              return width*height*4;
            }
            async copyTo(destination,options={}){
              const target=byteView(destination);
              if(target.length<this.allocationSize(options))throw new TypeError('Destination is too small');
              target.set(Uint8Array.fromBase64(host.frameBytes.call(this)));
              return [{offset:0,stride:this.codedWidth*4}];
            }
            clone(){return new VideoFrame(this)}
            close(){releaseBitmap(this)}
          }
          const decoderStates=new WeakMap();
          class ImageDecoder {
            static async isTypeSupported(type){return host.imageType(String(type).toLowerCase())}
            constructor(init){
              const type=String(init.type).toLowerCase(),data=byteView(init.data);
              if(!data.length)throw new TypeError('Empty image data');
              if(data.length>4194304)throw new RangeError('Image input exceeds 4 MiB');
              if(!host.imageType(type))throw new DOMException('Unsupported image type','NotSupportedError');
              const options={resizeWidth:init.desiredWidth,resizeHeight:init.desiredHeight};
              if((options.resizeWidth===undefined)!==(options.resizeHeight===undefined))throw new TypeError('Expected both desired dimensions');
              const encoded=data.toBase64();
              const first=copyBitmap(Object.create(VideoFrame.prototype),encoded,options,null,false,type,0);
              const info=bitmapState(first),track={animated:info.count>1,frameCount:info.count,
                repetitionCount:info.count===1?0:info.loops===0?Infinity:Math.max(0,info.loops-1),selected:true};
              const state={encoded,options,type,track,count:info.count,first,generation:0};
              decoderStates.set(this,state);
              const tracks={0:track,length:1,ready:Promise.resolve(),get selectedTrack(){return track.selected?track:null},
                get selectedIndex(){return track.selected?0:-1},*[Symbol.iterator](){yield track}};
              Object.defineProperties(this,{type:{value:type},tracks:{value:tracks},completed:{value:Promise.resolve()}});
            }
            get complete(){return decoderStates.has(this)}
            async decode(options={}){
              const state=decoderStates.get(this);
              if(!state||!state.track.selected)throw new DOMException('No selected image track','InvalidStateError');
              const index=Number(options.frameIndex??0);
              if(!Number.isInteger(index)||index<0||index>=state.count)throw new RangeError('Invalid frame index');
              const generation=state.generation;
              await Promise.resolve();
              if(generation!==state.generation)throw new DOMException('Image decoding was reset','AbortError');
              let image;
              if(!index&&state.first){image=state.first;state.first=null}
              else image=copyBitmap(Object.create(VideoFrame.prototype),state.encoded,state.options,null,false,state.type,index);
              return {image,complete:true};
            }
            reset(){const state=decoderStates.get(this);if(state)state.generation++}
            close(){
              const state=decoderStates.get(this);
              if(!state)return;
              state.generation++;state.track.selected=false;state.first?.close();state.encoded=null;
              decoderStates.delete(this);
            }
          }
          class OffscreenCanvasRenderingContext2D extends CanvasRenderingContext2D {}
          function initOffscreen(target,element){
            const id=idOf(element);
            host.prepareCanvas(id);
            host.source(target,id,true);
            offscreenElements.set(target,element);
            return target;
          }
          function offscreenSize(value){
            const n=Math.trunc(+value);
            if(!Number.isFinite(n)||n<0||n>8192)throw new RangeError('Invalid canvas dimension');
            return n;
          }
          class OffscreenCanvas extends EventTarget {
            constructor(width,height){
              super();
              width=offscreenSize(width);height=offscreenSize(height);
              if(width*height>16777216)throw new RangeError('Canvas pixel budget exceeded');
              const element=doc.createElement('canvas');
              element.width=width;element.height=height;
              initOffscreen(this,element);
            }
            get width(){return offscreenElements.get(this).width}
            get height(){return offscreenElements.get(this).height}
            set width(value){offscreenElements.get(this).width=offscreenSize(value)}
            set height(value){offscreenElements.get(this).height=offscreenSize(value)}
            getContext(type,options){
              if(type!=='2d')return null;
              let context=contexts.get(this);
              if(!context){
                context=new OffscreenCanvasRenderingContext2D(this,options);
                host.context(context,idOf(offscreenElements.get(this)));
                contexts.set(this,context);
              }
              return context;
            }
            transferToImageBitmap(){
              if(!contexts.has(this))throw new DOMException('Canvas has no context','InvalidStateError');
              return copyBitmap(Object.create(ImageBitmap.prototype),this,{},null,true);
            }
            async convertToBlob(){
              if(!this.width||!this.height)throw new DOMException('Empty canvas','IndexSizeError');
              const encoded=host.canvasPng.call(this,true);
              if(!encoded)throw new DOMException('Canvas cannot be exported within the readback budget','EncodingError');
              return new Blob([Uint8Array.fromBase64(encoded)],{type:'image/png'});
            }
          }
          HTMLCanvasElement.prototype.transferControlToOffscreen=function(){
            if(!(this instanceof HTMLCanvasElement))throw new TypeError('Expected a canvas');
            if(contexts.has(this)||transferredCanvases.has(this))throw new DOMException('Canvas is in use','InvalidStateError');
            const surface=initOffscreen(Object.create(OffscreenCanvas.prototype),this);
            transferredCanvases.add(this);
            return surface;
          };
          Object.assign(globalThis,{ImageBitmap,createImageBitmap,ImageDecoder,VideoFrame,OffscreenCanvas,OffscreenCanvasRenderingContext2D});
        """;
}
