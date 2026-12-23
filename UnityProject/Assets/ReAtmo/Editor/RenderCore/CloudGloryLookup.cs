using UnityEngine;

namespace ReAtmo.RenderCore
{
    internal static class CloudGloryLookup
    {
        private static readonly int ProfileId = Shader.PropertyToID("_RA_GloryProfile");
        private static readonly int BlurId = Shader.PropertyToID("_RA_CloudGloryBlur");
        private const float MaxBlurRadius = 0.04712389f;
        private static Texture2D profile;

        internal static bool Bind(MaterialPropertyBlock block, PlanetView planet, PassSettings settings, float pixelAngle)
        {
            if (!settings.DrawCloudGlory || planet.SunColor.maxColorComponent <= 0) return false;
            float source = planet.SunDiscRadius > 0 ? planet.SunDiscRadius : planet.GloryFallbackDiscRadius;
            if (!(source > 0)) return false;
            float blur = Mathf.Sqrt(source * source + pixelAngle * pixelAngle / 3f);
            if (blur >= MaxBlurRadius) return false;

            if (profile == null)
            {
                profile = new Texture2D(64, 8, TextureFormat.RGBA32, false, true)
                {
                    name = "ReAtmo liquid cloud glory phase",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
                profile.LoadRawTextureData(System.Convert.FromBase64String(ProfileRgba32));
                profile.Apply(false, true);
            }
            block.SetTexture(ProfileId, profile);
            block.SetFloat(BlurId, blur);
            return true;
        }

        internal static void Release()
        {
            if (profile == null) return;
            if (Application.isPlaying) Object.Destroy(profile);
            else Object.DestroyImmediate(profile);
            profile = null;
        }

        // RGB backscatter residuals for water droplets with radius 6.5 ± 0.5 µm.
        // Columns cover the first 8 degrees and rows integrate successively wider stellar discs.
        // The offline reference is described in the README.
        private const string ProfileRgba32 =
            "wbzA/765u/+3r63/rKCY/52Ogv+Mem3/e2he/2taWf9dUl//U1Bw/01Wiv9NY6n/U3fJ/16O5f9tqPj/gMH//5XX+v+r5+j/" +
            "we/N/9Pwq//h54f/6tdm/+3BTP/ppzr/3owz/81yNv+4W0L/n0lT/4U+aP9sOnv/VT2M/0JFl/81Up3/LmKc/y1ylv8zgIz/" +
            "P42B/06Vd/9gmm7/c5po/4SXZv+TkWj/n4ls/6aBcv+oeXj/pnJ+/6Btg/+Ya4f/jmuI/4NtiP95cIb/cXWE/2t5gf9ofn7/" +
            "aoJ9/26EfP9zhHz/eIR9/3yDfv9/gn//gIGA/4CAgP+AgID/gICA/7qztP+4sK//saik/6eakv+Zin//iXlu/3lpY/9rXWD/" +
            "XlVn/1VVd/9QW4//UWis/1Z6yP9hkeD/cKnx/4LA9/+X1PL/q+Ph/7/qyP/R6qn/3uKI/+bTaf/ovlH/5KZA/9qMOf/Kczz/" +
            "tV1G/55NVf+FQmj/bT56/1dAif9FSJT/OFSZ/zJimP8xcZP/N3+L/0GLgf9Qk3j/YZdw/3KYa/+DlWj/kZBp/5yJbf+jgXL/" +
            "pXl4/6Rzfv+eb4L/l2yG/41sh/+Dbof/enGG/3J1g/9seYH/an5//2uBff9vg3z/dIR9/3iDff98g37/f4F//4CBgP+AgID/" +
            "gICA/4CAgP+pnpb/p5uU/6KVjv+ZjIX/joF7/4J1dP92a3D/a2Ry/2Jge/9bYon/WWmb/1p1sP9ghMT/apfV/3iq3/+IveL/" +
            "mczc/6vXz/+83Lv/ytuj/9XUif/bx3H/3LVe/9ihUP/OjEr/wHdK/65lUf+ZV1v/hE5p/29Kdv9dS4L/TVCK/0JZj/89ZJD/" +
            "PHCN/0B7iP9JhYH/VYx6/2OQdP9xknD/f5Bu/4uMbv+Vh3D/m4F0/557eP+ddnz/mXKA/5Nwg/+McIT/hHGF/3xzhP91doP/" +
            "cHmB/259f/9vgH7/cYJ9/3WDff95g37/fYJ//3+Bf/+AgYD/gICA/4CAgP+AgID/kYN6/5CCev+Mf3r/h3t6/4F3ev95cn3/" +
            "cm+B/2xuiP9nb5H/ZXSc/2V7qP9ohbT/b5G+/3eexf+Dq8n/j7fH/53Awv+qxrj/tsmq/8DHm//HwIv/y7Z7/8qqbv/Gm2X/" +
            "vYtf/7J8Xf+jb1//k2Vk/4Nda/9zWXL/ZVl5/1lcf/9RYYP/TGiF/0tvhf9Od4P/VH6A/1yDfP9mh3n/cIl2/3qJdf+Dh3T/" +
            "i4R1/5CBdv+TfXj/k3p7/5J3ff+OdX//iXSB/4R0gf9/doL/eneB/3Z6gf90fID/dH5//3WAf/94gX7/eoF//32Bf/9/gX//" +
            "gICA/4CAgP+AgID/gICA/3pub/95bnD/eG50/3Zvev90cIH/cnOJ/3B2kv9vepv/b3+j/3CFqv9zjK//eJSz/36ctf+Fo7X/" +
            "jqqy/5evrv+gs6n/qLWj/6+0m/+0sZP/t6yL/7ilhP+2nX3/spR3/6uLc/+ignD/mHpu/41zbv+CbW//eGpx/29oc/9naHb/" +
            "YWl4/11se/9ccHz/XXR9/2B4fv9ke33/an59/3CAfP92gXv/fIF6/4GBef+FgHn/h356/4l9ev+Je3v/iHp8/4Z5ff+EeX7/" +
            "gXl//355gP98eoD/enyA/3l9gP96foD/e39//3yAf/99gH//f4CA/3+AgP+AgID/gICA/4CAgP9pZnv/aWd9/2lpgf9qbYf/" +
            "bHKP/254l/9wfp//dIWl/3eMqv98k63/gZmu/4aerf+Moqr/kaSm/5emof+cp53/oKaY/6SklP+mopH/qJ+O/6ebjP+ml4n/" +
            "o5OH/5+OhP+aioD/lYZ9/4+Cev+Jfnf/gnp0/313cv94dXL/c3Ny/3Byc/9tcXT/a3J2/2tyeP9rdHr/bHV8/253ff9weX7/" +
            "c3p+/3Z8fv95fX3/e358/35+fP+Afnv/gX57/4J+e/+CfXz/gnx8/4J8ff+BfH7/gHx//398f/9+fYD/fX2A/31+gP9+f4D/" +
            "foCA/3+AgP9/gID/gICA/4CAgP+AgID/Y22W/2Nul/9lcZn/aHac/2t7n/9wgqP/dYim/3qPqP+Alan/hpqo/4uepv+RoKL/" +
            "laGf/5mhmv+coJb/nZ2T/56bkP+emI7/nZWN/5ySjP+akIz/l42L/5SMiv+Rion/jomH/4uIhP+IhoH/hoV9/4ODev+BgHf/" +
            "f350/317c/97eXL/eXdy/3d1dP92c3b/dXN4/3Nzev9zc3z/cnV9/3J2fv9zeH//dHp+/3V7fv93fX3/eX59/3t/fP99f3z/" +
            "fn98/4B/fP+Bfnz/gX59/4J9fv+BfX7/gX1//4B9gP9/foD/f36A/39/gP9/f4D/f4CA/4CAgP+AgID/gICA/2iBsf9pgbH/" +
            "a4Ow/26Gr/9yiq3/d46r/32SqP+DlqX/iZmi/46cn/+TnZv/lp2Y/5mclf+bmpP/m5iQ/5uVj/+ako3/mI+M/5WNjP+Si4v/" +
            "j4mL/4yJi/+KiIr/iIiJ/4aIiP+FiIb/hYiD/4SHgf+Ehn7/hIV7/4ODef+DgHf/gn51/4F7df9/eXX/fXZ1/3t1dv95dHj/" +
            "d3N5/3V0e/90dHz/c3Z9/3N3fv9zeX7/dHt+/3V8fv93fn3/eX99/3t/ff99f3z/f398/4B/ff+Bf33/gn5+/4J+fv+Bfn//" +
            "gX5//4B+gP+Af4D/gH+A/4CAgP+AgID/gICA/4CAgP8=";
    }
}
