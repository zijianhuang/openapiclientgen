using Microsoft.OpenApi;
using System;
using System.CodeDom;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	public class ReturnRefBuilder
	{
		public ReturnRefBuilder(IComponentToCodeDom com2CodeDom, string actionName)
		{
			this.com2CodeDom = com2CodeDom;
			this.actionName = actionName;
		}

		readonly IComponentToCodeDom com2CodeDom;
		readonly string actionName;

		/// <summary>
		/// OpenAPI responses to the return type reference, according to the 200 response.
		/// </summary>
		/// <param name="op"></param>
		/// <returns>item2 indicates whether return is a string.</returns>
		public Tuple<CodeTypeReference, bool> GetOperationReturnTypeReference(OpenApiOperation op)
		{
			if (op.Responses.TryGetValue("200", out IOpenApiResponse goodResponse))
			{
				var r = HandleResponse(goodResponse);
				if (r != null)
				{
					return r;
				}
			}

			if (op.Responses.TryGetValue("201", out IOpenApiResponse goodResponse201))
			{
				var r = HandleResponse(goodResponse201);
				if (r != null)
				{
					return r;
				}
			}

			if (op.Responses.TryGetValue("default", out IOpenApiResponse goodResponseDefault))
			{
				var r = HandleResponse(goodResponseDefault);
				if (r != null)
				{
					return r;
				}
			}

			return Tuple.Create<CodeTypeReference, bool>(null, false);
		}

		Tuple<CodeTypeReference, bool> HandleResponse(IOpenApiResponse goodResponse){
			CodeTypeReference codeTypeReference;

			if (goodResponse.Content != null && goodResponse.Content.TryGetValue("application/json", out IOpenApiMediaType content)) // application/json has better to be first.
			{
				if (content == null || content.Schema == null)
				{
					return Tuple.Create<CodeTypeReference, bool>(null, false);
				}

				try
				{
					codeTypeReference = com2CodeDom.PropertySchemaToCodeTypeReference(content.Schema, actionName, "Return");
					Type simpleType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(content.Schema.Type?.ToJsonSchemaTypeString().ToLowerOrdinal(), content.Schema.Format);
					codeTypeReference.UserData[Fonlow.TypeScriptCodeDom.UserDataKeys.FieldTypeInfo] = new Fonlow.TypeScriptCodeDom.FieldTypeInfo
					{
						ClrType = simpleType, // client codes won't care about the other properties
					};

				}
				catch (ArgumentException ex)
				{
					throw new CodeGenOperationException(ex.Message) { Pending = true };
				}

				return Tuple.Create(codeTypeReference, false);
			}

			if (goodResponse.Content != null && goodResponse.Content.TryGetValue("text/plain", out content))
			{
				if (content.Schema != null)
				{
					var schemaType = content.Schema.Type;
					if (schemaType != null)
					{
						string schemaFormat = content.Schema.Format;
						Type type = TypeRefHelper.PrimitiveSwaggerTypeToClrType(schemaType.ToJsonSchemaTypeString().ToLowerOrdinal(), schemaFormat);
						return Tuple.Create(new CodeTypeReference(type), type == typeOfString);
					}
				}
			}

			return null;
		}

		static readonly Type typeOfString = typeof(string);
	}
}
