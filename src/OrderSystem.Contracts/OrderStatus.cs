using System.Text.Json.Serialization;

namespace OrderSystem.Contracts;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum OrderStatus
{
    Pending = 0,
    Processing = 1,
    Completed = 2,
    Failed = 3
}
