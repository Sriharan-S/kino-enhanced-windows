namespace Kino.Core.Media;

/// <summary>The picture's dynamic range, as the Picture panel names it.</summary>
public enum DynamicRange { Unknown, Sdr, Hdr10, Hlg, DolbyVision }

/// <summary>
/// HDR (owner request 2026-12-13). libmpv (vo=gpu-next on Direct3D 11) shows HDR video as HDR when Windows' HDR is on:
/// its <c>target-colorspace-hint</c> defaults to <c>auto</c> in 0.42, which sets the swap chain's colour space from the
/// display's parameters on D3D11 (HDR10 on an HDR desktop). Off, <c>no</c>, renders to an SDR swap chain, so gpu-next
/// tone-maps the HDR picture to SDR (its default tone mapping). The Picture panel shows the switch only when both the
/// video is HDR (<see cref="Detect"/>) and the window's display is in HDR mode (DXGI says the output's colour space is
/// <c>RGB_FULL_G2084_NONE_P2020</c>); it always shows the format.
/// </summary>
public static class Hdr
{
    /// <summary>
    /// From libmpv's properties: <c>video-params/gamma</c> ("pq" is HDR10, "hlg" is HLG), <c>video-params/primaries</c>
    /// ("bt.2020") and the video track's <c>dolby-vision-profile</c> (present only for Dolby Vision). Dolby Vision
    /// wins (its base layer is often HDR10 or HLG); PQ or HLG count as HDR even if the primaries aren't tagged. Nothing
    /// known yet (no video, still loading): <see cref="DynamicRange.Unknown"/>.
    /// </summary>
    public static DynamicRange Detect(string? gamma, string? primaries, string? dolbyVisionProfile)
    {
        if (int.TryParse(dolbyVisionProfile, out int dv) && dv > 0) return DynamicRange.DolbyVision;
        if (string.IsNullOrEmpty(gamma) || gamma == "auto") return DynamicRange.Unknown;
        return gamma.ToLowerInvariant() switch
        {
            "pq" => DynamicRange.Hdr10,
            "hlg" => DynamicRange.Hlg,
            _ => DynamicRange.Sdr,
        };
    }

    public static bool IsHdr(DynamicRange r) => r is DynamicRange.Hdr10 or DynamicRange.Hlg or DynamicRange.DolbyVision;

    /// <summary>The format's name in the Picture panel: "HDR10", "HLG", "Dolby Vision", "SDR", or null when unknown.</summary>
    public static string? Name(DynamicRange r) => r switch
    {
        DynamicRange.Hdr10 => "HDR10",
        DynamicRange.Hlg => "HLG",
        DynamicRange.DolbyVision => "Dolby Vision",
        DynamicRange.Sdr => "SDR",
        _ => null,
    };

    /// <summary>The HDR switch shows only for an HDR video on a display in HDR mode.</summary>
    public static bool ShowSwitch(DynamicRange video, bool displayHdr) => IsHdr(video) && displayHdr;

    /// <summary>libmpv's <c>target-colorspace-hint</c> for the saved choice: <c>auto</c> (HDR passes through on an HDR display) or <c>no</c> (tone-mapped to SDR).</summary>
    public static string ColourspaceHint(bool hdrOn) => hdrOn ? "auto" : "no";

    /// <summary>The line under the format, for the Picture panel.</summary>
    public static string Explain(DynamicRange video, bool displayHdr, bool hdrOn)
    {
        if (!IsHdr(video)) return "";
        if (!displayHdr) return "Shown in SDR: this display isn't in HDR mode (Windows Settings, Display, Use HDR).";
        return hdrOn ? "Shown in HDR on this display." : "Shown in SDR (tone-mapped).";
    }

    /// <summary>DXGI_COLOR_SPACE_RGB_FULL_G2084_NONE_P2020: the desktop of a display with Windows' HDR on.</summary>
    public const int DxgiHdr10ColourSpace = 12;

    /// <summary>A DXGI output colour space is HDR (HDR10, as Windows sets it when "Use HDR" is on).</summary>
    public static bool IsHdrColourSpace(int dxgiColourSpace) => dxgiColourSpace == DxgiHdr10ColourSpace;
}
