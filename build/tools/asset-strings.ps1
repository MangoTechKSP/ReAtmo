# Finds a text marker inside a binary asset file and prints the printable strings around each hit.
# Used to read facts about the game's own shaders (property names, queue tags) that are stored as plain text.
#   -File     asset file
#   -Pattern  ASCII text to look for
#   -Before / -After   bytes of context to scan for strings
#   -MaxHits  stop after this many hits
#   -MinLen   shortest string to print
param(
    [Parameter(Mandatory = $true)][string]$File,
    [Parameter(Mandatory = $true)][string]$Pattern,
    [int]$Before = 256,
    [int]$After = 4096,
    [int]$MaxHits = 4,
    [int]$MinLen = 4
)

Add-Type -TypeDefinition @'
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;

public static class AssetStrings
{
    public static List<long> Find(string file, string pattern, int maxHits)
    {
        byte[] needle = Encoding.ASCII.GetBytes(pattern);
        var hits = new List<long>();
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite, 1 << 20))
        {
            byte[] buf = new byte[(1 << 24) + needle.Length];
            long basePos = 0;
            int carry = 0;
            while (true)
            {
                int read = fs.Read(buf, carry, buf.Length - carry);
                if (read <= 0) break;
                int len = carry + read;
                for (int i = 0; i + needle.Length <= len; i++)
                {
                    if (buf[i] != needle[0]) continue;
                    int j = 1;
                    while (j < needle.Length && buf[i + j] == needle[j]) j++;
                    if (j == needle.Length)
                    {
                        hits.Add(basePos + i);
                        if (hits.Count >= maxHits) return hits;
                    }
                }
                carry = Math.Min(needle.Length - 1, len);
                Buffer.BlockCopy(buf, len - carry, buf, 0, carry);
                basePos += len - carry;
            }
        }
        return hits;
    }

    public static string Strings(string file, long from, int count, int minLen)
    {
        var sb = new StringBuilder();
        using (var fs = new FileStream(file, FileMode.Open, FileAccess.Read, FileShare.ReadWrite))
        {
            if (from < 0) from = 0;
            fs.Seek(from, SeekOrigin.Begin);
            byte[] buf = new byte[count];
            int read = fs.Read(buf, 0, count);
            var cur = new StringBuilder();
            for (int i = 0; i < read; i++)
            {
                byte b = buf[i];
                if (b >= 32 && b < 127) cur.Append((char)b);
                else
                {
                    if (cur.Length >= minLen) sb.Append(cur).Append(" | ");
                    cur.Length = 0;
                }
            }
            if (cur.Length >= minLen) sb.Append(cur);
        }
        return sb.ToString();
    }
}
'@

$hits = [AssetStrings]::Find($File, $Pattern, $MaxHits)
"{0}: {1} hit(s) for '{2}'" -f (Split-Path $File -Leaf), $hits.Count, $Pattern
foreach ($h in $hits) {
    "--- offset $h"
    [AssetStrings]::Strings($File, $h - $Before, $Before + $After, $MinLen)
}
