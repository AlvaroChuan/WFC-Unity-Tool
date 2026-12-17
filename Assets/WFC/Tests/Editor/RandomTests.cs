using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using WFC.Core;

namespace WFC.Core.Tests
{
    /// <summary>Shared counter-based RNG (design 001 step 4): reference values, uniformity, and C# == HLSL.</summary>
    public class RandomTests
    {
        const string CheckShader = "Assets/WFC/Tests/Editor/Shaders/RandomCheck.compute";

        [Test]
        public void HashMatchesPublishedPcgHash()
        {
            // Independent re-implementation of pcg_hash (Jarzynski & Olano 2020) with 64-bit arithmetic.
            for (uint v = 0; v < 10000; v += 7)
            {
                ulong state = (v * 747796405UL + 2891336453UL) & 0xFFFFFFFFUL;
                ulong word = (((state >> (int)((state >> 28) + 4)) ^ state) * 277803737UL) & 0xFFFFFFFFUL;
                Assert.AreEqual((uint)((word >> 22) ^ word), WfcRandom.Hash(v));
            }
        }

        [Test]
        public void RangeStaysInBoundsAndIsMultiplyHigh()
        {
            uint[] ns = { 1, 2, 3, 7, 64, 1000, 65537, 0x7FFFFFFF, 0xFFFFFFFF };
            uint[] rs = { 0, 1, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFE, 0xFFFFFFFF };
            foreach (uint n in ns)
            foreach (uint r in rs)
            {
                uint k = WfcRandom.Range(r, n);
                Assert.Less(k, n);
                Assert.AreEqual((uint)((ulong)r * n >> 32), k);
            }
        }

        [Test]
        public void DrawsAreUniform()
        {
            // Chi-square over 16 bins of Range(Mix(key, i), 16), the pattern every solver uses.
            const int bins = 16, samples = 160000;
            var counts = new int[bins];
            uint key = WfcRandom.Key(12345, WfcRandom.TieBreak);
            for (uint i = 0; i < samples; i++) counts[WfcRandom.Range(WfcRandom.Mix(key, i), (uint)bins)]++;
            double expected = (double)samples / bins, chi2 = 0;
            foreach (int c in counts) chi2 += (c - expected) * (c - expected) / expected;
            Assert.Less(chi2, 37.7, "chi-square, 15 dof, p = 0.001"); // critical value χ²(15, 0.999)
        }

        [Test]
        public void PurposesAndSeedsGiveDifferentStreams()
        {
            Assert.AreNotEqual(WfcRandom.Key(1, WfcRandom.TieBreak), WfcRandom.Key(1, WfcRandom.TileChoice));
            Assert.AreNotEqual(WfcRandom.Key(1, WfcRandom.TieBreak), WfcRandom.Key(2, WfcRandom.TieBreak));
        }

        [Test]
        public void HlslMatchesCSharp()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("No compute shader support (batch mode with -nographics?).");
            var shader = AssetDatabase.LoadAssetAtPath<ComputeShader>(CheckShader);
            Assert.IsNotNull(shader, "shader not found: " + CheckShader);

            var values = new List<uint> { 0, 1, 2, 0x7FFFFFFF, 0x80000000, 0xFFFFFFFE, 0xFFFFFFFF };
            var rng = new System.Random(7);
            while (values.Count < 4096) values.Add((uint)rng.Next() ^ ((uint)rng.Next() << 16));
            var ranges = new uint[values.Count];
            uint[] edge = { 1, 2, 3, 64, 1000, 65536, 65537, 0x7FFFFFFF, 0xFFFFFFFF };
            for (int i = 0; i < ranges.Length; i++)
                ranges[i] = i < edge.Length * 8 ? edge[i % edge.Length] : (uint)rng.Next(1, int.MaxValue);

            var results = new uint[values.Count * 4];
            var vb = new ComputeBuffer(values.Count, sizeof(uint));
            var nb = new ComputeBuffer(values.Count, sizeof(uint));
            var ob = new ComputeBuffer(results.Length, sizeof(uint));
            try
            {
                vb.SetData(values.ToArray());
                nb.SetData(ranges);
                int k = shader.FindKernel("CSMain");
                shader.SetBuffer(k, "Values", vb);
                shader.SetBuffer(k, "Ranges", nb);
                shader.SetBuffer(k, "Results", ob);
                shader.SetInt("count", values.Count);
                shader.Dispatch(k, (values.Count + 63) / 64, 1, 1);
                ob.GetData(results);
            }
            finally
            {
                vb.Release(); nb.Release(); ob.Release();
            }

            for (int i = 0; i < values.Count; i++)
            {
                uint v = values[i];
                Assert.AreEqual(WfcRandom.Hash(v), results[4 * i + 0], $"Hash({v})");
                Assert.AreEqual(WfcRandom.Key(v, (uint)i), results[4 * i + 1], $"Key({v}, {i})");
                Assert.AreEqual(WfcRandom.Mix(v, (uint)i), results[4 * i + 2], $"Mix({v}, {i})");
                Assert.AreEqual(WfcRandom.Range(v, ranges[i]), results[4 * i + 3], $"Range({v}, {ranges[i]})");
            }
        }
    }
}
