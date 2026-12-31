using Microsoft.OpenApi;
using System;
using System.Collections.Generic;
using System.Text;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	public static class SchemaNullable
	{
		public static bool IsNullable(this IOpenApiSchema schema)
		{
			return (schema.Type.Value & JsonSchemaType.Null) == JsonSchemaType.Null;
		}
	}
}
