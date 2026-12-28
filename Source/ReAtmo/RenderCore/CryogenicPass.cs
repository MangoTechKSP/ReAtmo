using UnityEngine;
using UnityEngine.Rendering;

namespace ReAtmo.RenderCore
{
    public static class CryogenicPass
    {
        public const string ShaderName = "ReAtmo/Environment/Cryogenic";

        public static float FrostLine(float current, float fill, float moisture, float elapsed)
        {
            float limit = Mathf.Clamp01(fill) * Mathf.InverseLerp(0.18f,0.65f,moisture);
            float speed = limit > current ? 0.14f : 0.035f;
            return Mathf.MoveTowards(current, limit, Mathf.Max(0,elapsed) * speed);
        }

        public static void Ice(CommandBuffer buffer, Material material, MaterialPropertyBlock props,
            Vector3 bottom, Vector3 up, Vector3 axis, Vector3 wind, float radius, float height,
            float age, float strength, Vector3 sun, float quality, float gravity = 9.81f)
        {
            if (material == null || strength < 0.01f || age < 0 || age >= 6.2f) return;
            props.Clear();
            props.SetVector(ShaderIds.RY_Anchor, new Vector4(bottom.x,bottom.y,bottom.z,radius));
            props.SetVector(ShaderIds.RY_Up, new Vector4(up.x,up.y,up.z,height));
            props.SetVector(ShaderIds.RY_Axis, new Vector4(axis.x,axis.y,axis.z,age));
            props.SetVector(ShaderIds.RY_Wind, new Vector4(wind.x,wind.y,wind.z,strength));
            props.SetVector(ShaderIds.RY_Field, new Vector4(0,0,0.5f * gravity,0));
            props.SetVector(ShaderIds.RY_Sun, sun);
            int pieces = Mathf.RoundToInt(Mathf.Lerp(28,56,Mathf.Clamp01((quality-0.5f)*2)) * Mathf.Lerp(0.44f,1,strength));
            buffer.DrawProcedural(Matrix4x4.identity, material, 1, MeshTopology.Triangles, pieces * 6, 1, props);
        }

        public static void Frost(CommandBuffer buffer, Material material, MaterialPropertyBlock props,
            Mesh mesh, Matrix4x4 matrix, int submesh, Vector3 bottom, Vector3 up, float height,
            float fill, float opacity, Vector3 sun)
        {
            props.Clear();
            props.SetVector(ShaderIds.RY_Anchor, bottom);
            props.SetVector(ShaderIds.RY_Up, new Vector4(up.x,up.y,up.z,height));
            props.SetVector(ShaderIds.RY_Field, new Vector4(fill,opacity,0,0));
            props.SetVector(ShaderIds.RY_Sun, sun);
            buffer.DrawMesh(mesh, matrix, material, submesh, 0, props);
        }
    }
}
