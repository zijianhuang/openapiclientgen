using Microsoft.OpenApi;
using System;
using System.Collections.Generic;
using System.Text;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	public static class OpenApiSchemaExtensions
	{
		public static bool IsNullable(this IOpenApiSchema schema)
		{
			if (schema.Type == null)
			{
				return false;
			}

			return (schema.Type.Value & JsonSchemaType.Null) == JsonSchemaType.Null;
		}

		public static string GetRefId(this IOpenApiSchema schema) => (schema as OpenApiSchemaReference)?.Reference.Id;

		public static string GetJsonSchemaTypeString(this JsonSchemaType jt)
		{
			var text = jt.ToString();
			return text.Replace("Null, ", String.Empty);
		}

		public static string GetJsonSchemaTypeString(this Nullable<JsonSchemaType> jt)
		{
			if (!jt.HasValue)
			{
				return String.Empty;
			}

			return GetJsonSchemaTypeString(jt.Value);
		}
	}
}
