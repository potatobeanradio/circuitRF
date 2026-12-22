// ================================================================
//  NpyNonFiniteAxisTests.cs  —  a NaN or infinite axis value in a .npy
//
//  An axis value that is not finite used to be written into __meta__ as a
//  bare NaN token: invalid JSON, so the file could never be read back, and
//  the JsonException escaped every caller's filter (Model Composer's
//  Export PDF took the application down with it). The writer now spells
//  such a value as the string "NaN" / "Infinity" / "-Infinity", and a
//  header that still will not parse is an InvalidDataException.
// ================================================================

using System;
using System.IO;
using System.Text;
using RfCore.Data;
using RfCore.Export;
using Xunit;

namespace RfCore.Tests;

public class NpyNonFiniteAxisTests
{
    private static DataSet WithNonFiniteAxis()
    {
        double[] pin = [-30, double.NaN, double.PositiveInfinity, double.NegativeInfinity];
        var ds = new DataSet();
        ds.Add("Pout", new DataCube([new Axis("Pin", pin, "dBm")], [1.0, 2.0, 3.0, 4.0]));
        return ds;
    }

    [Fact]
    public void NonFiniteAxisValues_RoundTrip()
    {
        var path = Path.Combine(Path.GetTempPath(), $"nonfinite_{Guid.NewGuid():N}.npy");
        try
        {
            DataSetExporter.Export(WithNonFiniteAxis(), path, ExportFormat.Npy);
            var (imported, _) = DataSetImporter.Import(path);
            Assert.Equal([-30, double.NaN, double.PositiveInfinity, double.NegativeInfinity],
                         imported["Pout"].Axes[0].Values);
        }
        finally { File.Delete(path); }
    }

    [Fact]
    public void UnparseableHeader_IsInvalidData_NotJsonException()
    {
        // The file as the old writer produced it: the same length, with the bare token.
        var path = Path.Combine(Path.GetTempPath(), $"nonfinite_{Guid.NewGuid():N}.npy");
        try
        {
            DataSetExporter.Export(WithNonFiniteAxis(), path, ExportFormat.Npy);
            byte[] bytes = File.ReadAllBytes(path);
            byte[] quoted = Encoding.ASCII.GetBytes("\"NaN\""), bare = Encoding.ASCII.GetBytes(" NaN ");
            int at = bytes.AsSpan().IndexOf(quoted);
            Assert.True(at >= 0);
            bare.CopyTo(bytes, at);
            File.WriteAllBytes(path, bytes);

            Assert.Throws<InvalidDataException>(() => DataSetImporter.Import(path));
        }
        finally { File.Delete(path); }
    }
}
