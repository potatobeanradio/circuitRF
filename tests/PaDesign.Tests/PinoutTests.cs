namespace CircuitRF.PaDesign.Tests;

/// <summary>Which pin does what: what is refused before anything is drawn.</summary>
public sealed class PinoutTests
{
    /// <summary>Every ready-made pinout can be routed, and each differs from the first.</summary>
    [Fact]
    public void TheReadyMadePinouts_AreAllRoutable()
    {
        Assert.All(Pinout.Ready, r => Assert.DoesNotContain(Pinout.Check(r.Pins), q => q.Error));
        Assert.Equal(Pinout.Ready.Count, Pinout.Ready.Select(r => string.Join(" ", r.Pins.Select(p => p.Name))).Distinct().Count());
    }

    /// <summary>A pin the routes do not reach, a net on no pin or on two, and RF in beside RF out are each refused by the function's name.</summary>
    [Fact]
    public void WhatTheRoutesDoNotReach_IsRefusedByName()
    {
        string[] Errors(params (int, string)[] rows) => [.. Pinout.Check(Pinout.Of(rows)).Where(q => q.Error).Select(q => q.Text)];
        Assert.Equal(["Main gate cannot be routed to pin 8: pin 9.", "Driver gate cannot be routed to pin 9: pin 8."], Errors((8, "VG_M"), (9, "VG_D")));
        Assert.Equal(["Peaking drain has no pin: pins 2 or 3."], Errors((3, "NC")));
        Assert.Equal(["Main drain is on pins 11 and 12: the module takes it to one."], Errors((12, "VDD_M")));
        Assert.Contains("RF in is beside RF out.", Errors((4, "OUT")));
    }

    /// <summary>A leadless package's table is the pads text the packaged design reads, and a device with no drain pad is refused.</summary>
    [Fact]
    public void ALeadlessPackagesTable_IsItsPadsText()
    {
        (string, string)[] rows = [("1", "VG_M"), ("2", "NC"), ("4", "VG_P"), ("5", "VDD_P"), ("7", "VBW_M"), ("8", "VDD_M")];
        Assert.Equal("G1 1, G2 4, D2 5, V1 7, D1 8", Pinout.PadText(rows));
        Assert.Empty(Pinout.CheckPads(rows));
        Assert.Equal("Main drain has no pad.", Assert.Single(Pinout.CheckPads(rows[..^1])).Text);
    }
}
