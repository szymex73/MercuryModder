using UAssetAPI.PropertyTypes.Objects;
using UAssetAPI.PropertyTypes.Structs;

namespace MercuryModder.Helpers;

public static class UAssetExtensions
{
    public static T Get<T>(this StructPropertyData str, string property)
        where T: PropertyData
    {
        PropertyData prop = str[property];
        if (prop == null) throw new KeyNotFoundException($"Struct {str} does not have a property {property}");
        if (prop.GetType() != typeof(T)) throw new Exception($"Property {str} is not of type {typeof(T)}");
        return prop as T;
    }
    
    public static bool TryGetValue<T>(this StructPropertyData str, string property, out T value)
    {
        PropertyData prop = str[property];
        if (prop == null) {
            value = default!;
            return false;
        }
        value = prop.ConvertTo<T>();
        return true;
    }

    public static T GetValue<T>(this StructPropertyData str, string property)
    {
        if (!str.TryGetValue<T>(property, out var value)) throw new KeyNotFoundException($"Struct {str} does not have a property {property}");
        return value;
    }

    public static T GetValue<T>(this StructPropertyData str, string property, T defaultValue)
    {
        if (!str.TryGetValue<T>(property, out var value)) return defaultValue;
        return value;
    }

    public static T[] GetArray<T>(this StructPropertyData str, string property)
    {
        ArrayPropertyData arr = str.Get<ArrayPropertyData>(property);
        return arr.Value.Select(prop => prop.ConvertTo<T>()).ToArray();
    }

    public static T ConvertTo<T>(this PropertyData prop)
    {
        object raw = prop switch {
            BytePropertyData { ByteType: BytePropertyType.FName } b => b.EnumValue,
            BytePropertyData b => b.Value,
            FloatPropertyData f => f.Value,
            DoublePropertyData d => d.Value,
            _ => prop.RawValue,
        };
        Type target = typeof(T);

        if (target == typeof(string)) return (T) (object) (raw?.ToString() ?? "");
        if (raw == null) throw new Exception($"Property {prop.Name} has no value");
        if ((raw is float or double) && Type.GetTypeCode(target) is >= TypeCode.SByte and <= TypeCode.UInt64) {
            throw new InvalidCastException($"Property {prop.Name} wont losslessly convert from {prop.GetType().Name} to {typeof(T).Name}");
        }

        return (T) Convert.ChangeType(raw, target);
    }
}