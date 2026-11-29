using System.Text.Json.Nodes;
using Microsoft.OpenApi;
using Swashbuckle.AspNetCore.SwaggerGen;

namespace HamzetWasl.Api.OpenApi;

/// <summary>
/// Declares the allowed values of the enumerated fields so the clients can generate typed
/// enums. The values are the ones the SQL CHECK constraints and the domain constants use.
/// </summary>
public sealed class ApiEnumSchemaFilter : ISchemaFilter
{
    private static readonly IReadOnlyDictionary<string, string[]> Enums =
        new Dictionary<string, string[]>(StringComparer.OrdinalIgnoreCase)
        {
            ["role"] = ["disabled_user", "volunteer", "association", "company", "shop", "admin"],
            ["needType"] = ["visual", "motor", "hearing"],
            ["needTypes"] = ["visual", "motor", "hearing"],
            ["theme"] = ["system", "light", "dark", "high_contrast"],
            ["interactionMode"] = ["touch", "keyboard", "screen_reader", "voice"],
            ["notificationMode"] = ["in_app", "push", "visual_alert", "vibration"],
            ["helpMode"] = ["online_only", "online_and_field"], // volunteer profile; help requests override below
            ["skillLevel"] = ["beginner", "intermediate", "advanced"],
            ["platform"] = ["facebook", "linkedin", "instagram"],
            ["visibility"] = ["public", "followers", "private"],
            ["accountStatus"] = ["active", "pending_approval", "suspended", "banned", "deleted"],
            ["approvalStatus"] = ["pending", "approved", "rejected"],
            ["reviewStatus"] = ["pending", "approved", "rejected"],
            ["verificationStatus"] = ["unverified", "pending", "interview_scheduled", "approved", "rejected"],
            ["result"] = ["passed", "failed"],
            ["outcome"] = ["success", "failure"],
            ["evidenceType"] = ["national_id_front", "national_id_back", "face_photo"],
            ["documentType"] = ["commercial_register", "tax_card", "address_proof", "license"],
            ["channel"] = ["in_app", "push", "visual_alert", "vibration"],
            ["currentStep"] = ["email", "phone", "national_id_front", "national_id_back", "social_links",
                "face_photo", "interview", "decision", "admin_review", "completed", "reapply"]
        };

    // Properties whose allowed values depend on the schema that declares them. They win over the
    // generic table above, which is keyed by property name alone: a name like "type" or "helpMode"
    // means different things on different contracts. A null list removes the enum (free text).
    private static readonly IReadOnlyDictionary<string, string[]?> Overrides =
        new Dictionary<string, string[]?>(StringComparer.OrdinalIgnoreCase)
        {
            ["ReactRequest.type"] = ["like", "support", "thanks"],
            ["JobReactRequest.type"] = ["like", "support", "thanks"],
            ["NotificationDto.type"] = NotificationTypeValues(),
            ["FacilityInput.type"] = null,
            ["FacilityDto.type"] = null,
            ["CreateHelpRequestRequest.helpMode"] = ["online", "field"],
            ["HelpRequestDto.helpMode"] = ["online", "field"]
        };

    private static string[] NotificationTypeValues() =>
        typeof(HamzetWasl.Domain.Constants.NotificationTypes)
            .GetFields(System.Reflection.BindingFlags.Public | System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.FlattenHierarchy)
            .Where(f => f.IsLiteral && f.FieldType == typeof(string))
            .Select(f => (string)f.GetRawConstantValue()!)
            .ToArray();

    public void Apply(IOpenApiSchema schema, SchemaFilterContext context)
    {
        if (schema is not OpenApiSchema concrete || concrete.Properties is null || concrete.Properties.Count == 0)
        {
            return;
        }

        foreach (var property in concrete.Properties)
        {
            if (property.Value is not OpenApiSchema propertySchema)
            {
                continue;
            }

            string[]? values;
            if (Overrides.TryGetValue($"{context.Type.Name}.{property.Key}", out var overridden))
            {
                if (overridden is null) continue;
                values = overridden;
            }
            else if (!Enums.TryGetValue(property.Key, out values))
            {
                continue;
            }

            var enumValues = values.Select(value => (JsonNode)JsonValue.Create(value)!).ToList();

            // A collection (for example needTypes) must stay an array: the allowed values belong
            // to its items, not to the property itself. Overriding the property type to string
            // here would publish an invalid contract for the multi-need-type list.
            if (propertySchema.Items is OpenApiSchema itemsSchema)
            {
                itemsSchema.Enum = enumValues;
                itemsSchema.Type = JsonSchemaType.String;
            }
            else
            {
                propertySchema.Enum = enumValues;
                propertySchema.Type = JsonSchemaType.String;
            }
        }
    }
}
