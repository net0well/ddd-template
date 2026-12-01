using System.Text.Json;
using System.Text.Json.Serialization;
using SharedKernel.Results;

namespace Web.Api.Http;

/// <summary>
/// Writes every <see cref="CommandResult"/> with the same shape: <c>{ success, data, notifications, traceId }</c>.
/// <c>data</c> is <c>null</c> on failure and for commands without a value — without this, a failed
/// <c>CommandResult&lt;Guid&gt;</c> would send <c>"00000000-…"</c>.
/// </summary>
/// <remarks>
/// A factory: each <see cref="CommandResult{TData}"/> gets a typed converter that serializes <c>data</c> as
/// <c>TData</c>, with no reflection or boxing per response.
/// </remarks>
internal sealed class CommandResultJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert) =>
        typeToConvert == typeof(CommandResult) ||
        typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(CommandResult<>);

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options) =>
        typeToConvert == typeof(CommandResult)
            ? new CommandResultConverter()
            : (JsonConverter)Activator.CreateInstance(
                typeof(CommandResultConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]))!;

    private static void WriteStart(Utf8JsonWriter writer, CommandResult value, JsonSerializerOptions options)
    {
        writer.WriteStartObject();
        writer.WriteBoolean(Name(nameof(CommandResult.Success), options), value.Success);
        writer.WritePropertyName(Name("Data", options));
    }

    private static void WriteEnd(Utf8JsonWriter writer, CommandResult value, JsonSerializerOptions options)
    {
        writer.WritePropertyName(Name(nameof(CommandResult.Notifications), options));
        JsonSerializer.Serialize(writer, value.Notifications, options);

        writer.WriteString(Name(nameof(CommandResult.TraceId), options), value.TraceId);

        writer.WriteEndObject();
    }

    private static string Name(string propertyName, JsonSerializerOptions options) =>
        options.PropertyNamingPolicy?.ConvertName(propertyName) ?? propertyName;

    private sealed class CommandResultConverter : JsonConverter<CommandResult>
    {
        public override CommandResult Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("CommandResult is only written to responses.");

        public override void Write(Utf8JsonWriter writer, CommandResult value, JsonSerializerOptions options)
        {
            WriteStart(writer, value, options);
            writer.WriteNullValue();
            WriteEnd(writer, value, options);
        }
    }

    private sealed class CommandResultConverter<TData> : JsonConverter<CommandResult<TData>>
    {
        public override CommandResult<TData> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            throw new NotSupportedException("CommandResult is only written to responses.");

        public override void Write(Utf8JsonWriter writer, CommandResult<TData> value, JsonSerializerOptions options)
        {
            WriteStart(writer, value, options);

            if (value.Success && value.Data is not null)
            {
                JsonSerializer.Serialize(writer, value.Data, options);
            }
            else
            {
                writer.WriteNullValue();
            }

            WriteEnd(writer, value, options);
        }
    }
}
