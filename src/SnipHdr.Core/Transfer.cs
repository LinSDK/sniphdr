namespace SnipHdr.Core;

/// <summary>Curve that relates encoded SDR values to linear light.</summary>
public enum TransferFunction
{
    /// <summary>IEC 61966-2-1 piecewise sRGB. DWM uses this for SDR content in HDR mode.</summary>
    SrgbPiecewise,

    /// <summary>Pure 2.2 power curve. Only used to compare against in measurements.</summary>
    Gamma22,
}

public static class Transfer
{
    /// <summary>Encoded value in [0, 1] to linear light in [0, 1].</summary>
    public static double ToLinear(double encoded, TransferFunction transfer) => transfer switch
    {
        TransferFunction.SrgbPiecewise => encoded <= 0.04045
            ? encoded / 12.92
            : Math.Pow((encoded + 0.055) / 1.055, 2.4),
        TransferFunction.Gamma22 => Math.Pow(encoded, 2.2),
        _ => throw new ArgumentOutOfRangeException(nameof(transfer)),
    };

    /// <summary>Linear light in [0, 1] to encoded value in [0, 1].</summary>
    public static double ToEncoded(double linear, TransferFunction transfer) => transfer switch
    {
        TransferFunction.SrgbPiecewise => linear <= 0.0031308
            ? linear * 12.92
            : 1.055 * Math.Pow(linear, 1 / 2.4) - 0.055,
        TransferFunction.Gamma22 => Math.Pow(linear, 1 / 2.2),
        _ => throw new ArgumentOutOfRangeException(nameof(transfer)),
    };
}
