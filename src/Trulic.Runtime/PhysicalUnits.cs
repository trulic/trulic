using System;

namespace Trulic.Runtime;

// Physical unit types for Trulic
// These are lightweight structs that will be backed by UnitsNet when available
// For now, they use simple scalar values with explicit unit tracking

/// <summary>
/// Represents a weight/mass measurement.
/// Backed by UnitsNet.Mass when available, otherwise uses a simple struct.
/// </summary>
public readonly struct TrulicWeight : IEquatable<TrulicWeight>
{
    private readonly decimal _kilograms;

    private TrulicWeight(decimal kilograms)
    {
        _kilograms = kilograms;
    }

    public static TrulicWeight FromKilograms(decimal kg) => new(kg);
    public static TrulicWeight FromGrams(decimal g) => new(g / 1000m);
    public static TrulicWeight FromPounds(decimal lb) => new(lb * 0.453592m);

    public decimal Kilograms => _kilograms;
    public decimal Grams => _kilograms * 1000m;
    public decimal Pounds => _kilograms / 0.453592m;

    public static TrulicWeight operator +(TrulicWeight a, TrulicWeight b) =>
        new(a._kilograms + b._kilograms);

    public static TrulicWeight operator -(TrulicWeight a, TrulicWeight b) =>
        new(a._kilograms - b._kilograms);

    public bool Equals(TrulicWeight other) => _kilograms == other._kilograms;
    public override bool Equals(object? obj) => obj is TrulicWeight other && Equals(other);
    public override int GetHashCode() => _kilograms.GetHashCode();
    public override string ToString() => $"{_kilograms}kg";

    public static bool operator ==(TrulicWeight left, TrulicWeight right) => left.Equals(right);
    public static bool operator !=(TrulicWeight left, TrulicWeight right) => !left.Equals(right);
}

/// <summary>
/// Represents a length/distance measurement.
/// Backed by UnitsNet.Length when available, otherwise uses a simple struct.
/// </summary>
public readonly struct TrulicLength : IEquatable<TrulicLength>
{
    private readonly decimal _meters;

    private TrulicLength(decimal meters)
    {
        _meters = meters;
    }

    public static TrulicLength FromMeters(decimal m) => new(m);
    public static TrulicLength FromCentimeters(decimal cm) => new(cm / 100m);
    public static TrulicLength FromFeet(decimal ft) => new(ft * 0.3048m);

    public decimal Meters => _meters;
    public decimal Centimeters => _meters * 100m;
    public decimal Feet => _meters / 0.3048m;

    public static TrulicLength operator +(TrulicLength a, TrulicLength b) =>
        new(a._meters + b._meters);

    public static TrulicLength operator -(TrulicLength a, TrulicLength b) =>
        new(a._meters - b._meters);

    public bool Equals(TrulicLength other) => _meters == other._meters;
    public override bool Equals(object? obj) => obj is TrulicLength other && Equals(other);
    public override int GetHashCode() => _meters.GetHashCode();
    public override string ToString() => $"{_meters}m";

    public static bool operator ==(TrulicLength left, TrulicLength right) => left.Equals(right);
    public static bool operator !=(TrulicLength left, TrulicLength right) => !left.Equals(right);
}

/// <summary>
/// Represents a volume measurement.
/// Backed by UnitsNet.Volume when available, otherwise uses a simple struct.
/// </summary>
public readonly struct TrulicVolume : IEquatable<TrulicVolume>
{
    private readonly decimal _liters;

    private TrulicVolume(decimal liters)
    {
        _liters = liters;
    }

    public static TrulicVolume FromLiters(decimal l) => new(l);
    public static TrulicVolume FromMilliliters(decimal ml) => new(ml / 1000m);
    public static TrulicVolume FromGallons(decimal gal) => new(gal * 3.78541m);

    public decimal Liters => _liters;
    public decimal Milliliters => _liters * 1000m;
    public decimal Gallons => _liters / 3.78541m;

    public static TrulicVolume operator +(TrulicVolume a, TrulicVolume b) =>
        new(a._liters + b._liters);

    public static TrulicVolume operator -(TrulicVolume a, TrulicVolume b) =>
        new(a._liters - b._liters);

    public bool Equals(TrulicVolume other) => _liters == other._liters;
    public override bool Equals(object? obj) => obj is TrulicVolume other && Equals(other);
    public override int GetHashCode() => _liters.GetHashCode();
    public override string ToString() => $"{_liters}L";

    public static bool operator ==(TrulicVolume left, TrulicVolume right) => left.Equals(right);
    public static bool operator !=(TrulicVolume left, TrulicVolume right) => !left.Equals(right);
}
