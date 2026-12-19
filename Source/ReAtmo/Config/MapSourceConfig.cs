using System.Collections.Generic;

namespace ReAtmo.Config
{
    public enum MapProjection { Equirect, Cube }

    /// <summary>
    /// Where a global map (cloud coverage, cloud type, ...) comes from. A map is either one texture or a grid
    /// of tiles, which is how maps larger than the 16384-pixel hardware limit are expressed. Inside the map
    /// node (COVERAGE, TYPE_MAP, ...), one of:
    ///
    ///   map = Pack/Textures/clouds                     a single texture
    ///   TILES                                          a grid of equirect tiles, listed row by row,
    ///   {                                              west to east, north to south
    ///       columns = 2
    ///       rows = 1
    ///       tile = Pack/Textures/clouds_west
    ///       tile = Pack/Textures/clouds_east
    ///   }
    ///   CUBE                                           six cube faces: xp, xn, yp, yn, zp, zn
    ///   {
    ///       xp = Pack/Textures/clouds_xp
    ///       ...
    ///   }
    ///
    /// Optional alongside any of them: channel = R|G|B|A (which channel holds the data), clamp = true.
    /// </summary>
    public sealed class MapSourceConfig
    {
        public static readonly string[] CubeFaceKeys = { "xp", "xn", "yp", "yn", "zp", "zn" };

        public MapProjection Projection = MapProjection.Equirect;
        public int Columns = 1;
        public int Rows = 1;
        public readonly List<string> Tiles = new List<string>();
        public char Channel = 'R';
        public bool Clamp;

        public bool IsValid { get { return Tiles.Count > 0 && Tiles.Count == (long)Columns * Rows; } }
        public bool IsTiled { get { return Tiles.Count > 1; } }

        public static MapSourceConfig Parse(ConfigNode node, string context, List<string> problems)
        {
            var result = new MapSourceConfig();
            if (node == null) return result;

            ConfigNode cube = node.GetNode("CUBE");
            ConfigNode tiles = node.GetNode("TILES");

            if (cube != null)
            {
                result.Projection = MapProjection.Cube;
                result.Columns = 6;
                result.Rows = 1;
                foreach (string face in CubeFaceKeys)
                {
                    string path = cube.GetValue(face);
                    if (string.IsNullOrEmpty(path)) problems.Add(context + ": CUBE is missing face '" + face + "'");
                    else result.Tiles.Add(path.Trim());
                }
            }
            else if (tiles != null)
            {
                int c, r;
                if (int.TryParse(tiles.GetValue("columns"), out c) && c > 0) result.Columns = c;
                if (int.TryParse(tiles.GetValue("rows"), out r) && r > 0) result.Rows = r;
                foreach (string t in tiles.GetValues("tile"))
                    if (!string.IsNullOrEmpty(t)) result.Tiles.Add(t.Trim());
                if (result.Tiles.Count != (long)result.Columns * result.Rows)
                    problems.Add(context + ": TILES lists " + result.Tiles.Count + " tiles but columns x rows = " + (result.Columns * result.Rows));
            }
            else
            {
                string map = node.GetValue("map");
                if (!string.IsNullOrEmpty(map)) result.Tiles.Add(map.Trim());
            }

            string channel = node.GetValue("channel");
            if (!string.IsNullOrWhiteSpace(channel))
            {
                char ch = char.ToUpperInvariant(channel.Trim()[0]);
                if (ch == 'R' || ch == 'G' || ch == 'B' || ch == 'A') result.Channel = ch;
                else problems.Add(context + ": unknown channel '" + channel + "'");
            }
            bool clamp;
            if (bool.TryParse(node.GetValue("clamp"), out clamp)) result.Clamp = clamp;

            string projection = node.GetValue("projection");
            if (!string.IsNullOrEmpty(projection) && cube == null)
            {
                if (string.Equals(projection.Trim(), "Cube", System.StringComparison.OrdinalIgnoreCase))
                    problems.Add(context + ": projection = Cube needs a CUBE node with six faces");
                else if (!string.Equals(projection.Trim(), "Equirect", System.StringComparison.OrdinalIgnoreCase))
                    problems.Add(context + ": unknown projection '" + projection + "'");
            }
            return result;
        }
    }
}
