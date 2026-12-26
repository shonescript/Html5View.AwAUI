namespace Shone.Html5;

internal sealed partial class PageScript
{
    // Inline sessions only. Viewer space has no device pose or positional tracking.
    private const string InlineXrBindings = """
          if(globalThis.isSecureContext){
            const sessions=new Set(),sessionToken={};
            class XRReferenceSpace extends EventTarget {
              constructor(token,session){
                super();if(token!==sessionToken)throw new TypeError('Illegal constructor');
                this._session=session;
              }
            }
            class XRFrame {
              constructor(token,session,time){
                if(token!==sessionToken)throw new TypeError('Illegal constructor');
                this.session=session;this.predictedDisplayTime=time;this._active=true;
              }
              _space(space){
                if(!this._active||space?._session!==this.session)throw new DOMException('Inactive frame or wrong space','InvalidStateError');
              }
              getPose(space,base){
                this._space(space);this._space(base);
                const transform={position:{x:0,y:0,z:0,w:1},orientation:{x:0,y:0,z:0,w:1},
                  matrix:new Float32Array([1,0,0,0,0,1,0,0,0,0,1,0,0,0,0,1])};
                transform.inverse=transform;
                return {emulatedPosition:true,transform};
              }
              getViewerPose(space){
                const pose=this.getPose(space,space);
                const {inlineVerticalFieldOfView,depthNear,depthFar}=this.session.renderState;
                const f=1/Math.tan(inlineVerticalFieldOfView/2),range=depthNear-depthFar;
                const aspect=host.mediaWidth()/Math.max(1,host.mediaHeight());
                const projectionMatrix=new Float32Array([f/aspect,0,0,0,0,f,0,0,0,0,(depthNear+depthFar)/range,-1,
                  0,0,2*depthNear*depthFar/range,0]);
                pose.views=Object.freeze([{eye:'none',transform:pose.transform,projectionMatrix}]);
                return pose;
              }
            }
            class XRSession extends EventTarget {
              constructor(token){
                super();if(token!==sessionToken)throw new TypeError('Illegal constructor');
                this._pending=new Set();this.inputSources=Object.freeze([]);
                this.enabledFeatures=Object.freeze(['viewer']);this.environmentBlendMode='opaque';
                this.interactionMode='screen-space';
                this.renderState=Object.freeze({baseLayer:null,depthNear:0.1,depthFar:1000,inlineVerticalFieldOfView:Math.PI/2});
              }
              get visibilityState(){return sessions.has(this)?doc.visibilityState:'hidden'}
              _ensure(){if(!sessions.has(this))throw new DOMException('Session ended','InvalidStateError')}
              async requestReferenceSpace(kind){
                this._ensure();
                if(kind!=='viewer')throw new DOMException('Tracking unavailable','NotSupportedError');
                return new XRReferenceSpace(sessionToken,this);
              }
              updateRenderState(options={}){
                this._ensure();
                if(options.baseLayer||options.layers?.length)throw new DOMException('XR layers unavailable','NotSupportedError');
                const next={...this.renderState};
                for(const key of ['depthNear','depthFar','inlineVerticalFieldOfView']){
                  if(options[key]!=null)next[key]=Number(options[key]);
                  if(!Number.isFinite(next[key])||next[key]<=0)throw new TypeError('Invalid projection');
                }
                if(next.depthFar<=next.depthNear||next.inlineVerticalFieldOfView>=Math.PI)throw new TypeError('Invalid projection');
                this.renderState=Object.freeze(next);
              }
              requestAnimationFrame(callback){
                this._ensure();
                if(typeof callback!=='function')throw new TypeError('Expected callback');
                if(this._pending.size>=256)throw new RangeError('Too many frame requests');
                const handle=host.request(time=>{
                  if(!this._pending.delete(handle)||!sessions.has(this))return;
                  const frame=new XRFrame(sessionToken,this,time);
                  try{callback(time,frame)}finally{frame._active=false}
                });
                this._pending.add(handle);return handle;
              }
              cancelAnimationFrame(handle){if(this._pending.delete(handle))host.cancel(handle)}
              async end(){
                this._ensure();sessions.delete(this);
                for(const handle of this._pending)host.cancel(handle);
                this._pending.clear();this.dispatchEvent(new Event('end'));
              }
            }
            class XRSystem extends EventTarget {
              async isSessionSupported(mode){return mode==='inline'}
              async requestSession(mode,options={}){
                if(mode!=='inline'||Array.from(options.requiredFeatures??[]).some(feature=>feature!=='viewer'))
                  throw new DOMException('Only inline viewer sessions are supported','NotSupportedError');
                if(sessions.size>=8)throw new DOMException('Session limit exceeded','QuotaExceededError');
                const session=new XRSession(sessionToken);sessions.add(session);return session;
              }
            }
            Object.defineProperty(globalThis.navigator,'xr',{value:new XRSystem(),enumerable:true});
            Object.assign(globalThis,{XRSystem,XRSession,XRFrame,XRReferenceSpace});
          }
        """;
}
