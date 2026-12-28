using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    // A split local scene clears the far camera's depth before drawing the
    // near layer. Retain only the projected light discs, never the full frame.
    internal sealed class LensDepthAtlas
    {
        const int Slots = 8, Side = 48;
        readonly int[] keys = new int[Slots];
        RenderTexture atlas;
        int frame = -1, count;
        Camera owner, partner;
        Vector3 origin;
        Matrix4x4 projection, view;
        int width, height;

        internal void Begin(Camera far, Camera near, int index)
        {
            frame=index;
            count=0;
            owner=far;
            origin=far.transform.position;
            partner=near;
            view=far.worldToCameraMatrix;
            projection=far.projectionMatrix;
            width=far.pixelWidth;
            height=far.pixelHeight;
        }

        internal bool Matches(Camera far, Camera near, int index)
        {
            if (index!=frame || far==null || owner!=far || near==null ||
                partner!=near || near.orthographic || near.farClipPlane<far.nearClipPlane ||
                near.pixelWidth!=width || near.pixelHeight!=height ||
                (near.transform.position-origin).sqrMagnitude>1e-6f) return false;
            // Camera mods can override the view without moving the transform.
            var v=near.worldToCameraMatrix;
            if ((v.GetColumn(3)-view.GetColumn(3)).sqrMagnitude>1e-6f) return false;
            for (int i=0;i<3;i++)
                if ((v.GetColumn(i)-view.GetColumn(i)).sqrMagnitude>1e-10f) return false;
            // Depth rows may differ, but both cameras must trace the same rays.
            var p=near.projectionMatrix;
            return (p.GetRow(0)-projection.GetRow(0)).sqrMagnitude<1e-9f &&
                (p.GetRow(1)-projection.GetRow(1)).sqrMagnitude<1e-9f &&
                (p.GetRow(3)-projection.GetRow(3)).sqrMagnitude<1e-9f;
        }

        internal void Capture(CommandBuffer cb, Material lens, SunFlareView source, int key, Vector2 screen)
        {
            if (count==Slots || owner==null || lens.passCount<3) return;
            if (source.EyeDepth>0 && source.EyeDepth<owner.nearClipPlane) return;
            if (atlas==null)
            {
                var format=SystemInfo.SupportsRenderTextureFormat(RenderTextureFormat.R8)
                    ? RenderTextureFormat.R8 : RenderTextureFormat.ARGB32;
                atlas=new RenderTexture(Side*Slots,Side,0,format,RenderTextureReadWrite.Linear) {
                    name="ReAtmo far lens coverage", filterMode=FilterMode.Bilinear,
                    wrapMode=TextureWrapMode.Clamp, hideFlags=HideFlags.HideAndDontSave };
            }
            if (!atlas.IsCreated() && !atlas.Create()) return;
            if (count==0) cb.SetRenderTarget(atlas,RenderBufferLoadAction.DontCare,RenderBufferStoreAction.Store);
            cb.SetViewport(new Rect(count*Side,0,Side,Side));
            keys[count++]=key;
            var block=PlanetPasses.block;
            block.Clear();
            SunFlarePass.BindDisc(block,source,owner,screen);
            block.SetVector(ShaderIds.RL_Ray,new Vector4(0,0,0,source.EyeDepth));
            cb.DrawProcedural(Matrix4x4.identity,lens,2,MeshTopology.Triangles,3,1,block);
        }

        internal void End(CommandBuffer cb)
        {
            if (count>0) cb.SetRenderTarget(BuiltinRenderTextureType.CameraTarget);
        }

        internal void Bind(SunFlareView source,int key)
        {
            source.FarMask=null;
            if (count==0 || atlas==null || !atlas.IsCreated()) return;
            for (int i=0;i<count;i++)
                if (keys[i]==key)
                {
                    source.FarMask=atlas;
                    source.FarTile=new Vector4(1f/Slots,i/(float)Slots,0,0);
                    return;
                }
        }

        internal void Release()
        {
            count=0;
            frame=-1;
            owner=partner=null;
            if (atlas==null) return;
            atlas.Release();
            if (Application.isPlaying) Object.Destroy(atlas);
            else Object.DestroyImmediate(atlas);
            atlas=null;
        }
    }
}
