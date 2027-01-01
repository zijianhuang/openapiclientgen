using Microsoft.OpenApi;
using System;
using System.CodeDom;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	public class BodyContentRefBuilder
	{
		public BodyContentRefBuilder(IComponentToCodeDom com2CodeDom, string actionName, IRenamer renamer)
		{
			this.com2CodeDom = com2CodeDom;
			this.actionName = actionName;
			this.renamer = renamer;	

		}

		readonly IComponentToCodeDom com2CodeDom;
		readonly string actionName;
		readonly IRenamer renamer;

		/// <summary>
		/// Get CodeTypeReference and description of requestBody of operation.
		/// </summary>
		/// <param name="op"></param>
		/// <returns>bool is whether to support generating codes for this.</returns>
		public Tuple<CodeTypeReference, string, bool> GetBodyContent(OpenApiOperation op, string httpMethod, string path, bool dotsToNamespaces)
		{
			if (op.RequestBody?.Content != null)
			{
				IOpenApiMediaType content;
				string description = op.RequestBody.Description;

				if (op.RequestBody is OpenApiRequestBodyReference { Reference.Id: { } requestBodyId })
				{
					if (op.RequestBody.Content.TryGetValue("application/json", out content)
						&& content.Schema?.Type is { } schemaType
						&& (schemaType & ~JsonSchemaType.Null) != JsonSchemaType.Object) //the request has a JSON body whose schema declares a type, and that type isn't an object (ignoring nullability).
					{
						try
						{
							return Tuple.Create(com2CodeDom.PropertySchemaToCodeTypeReference(content.Schema, actionName, httpMethod + "Body"), description, true);
						}
						catch (ArgumentException ex)
						{
							throw new CodeGenOperationException($"Definition {path}=>{httpMethod} for op.RequestBody.Reference triggers error: {ex.Message}");
						}
					}

					var ns = dotsToNamespaces ? NameFunc.GetNamespaceOfClassName(requestBodyId) : string.Empty;
					string typeName = renamer.RefineTypeName(requestBodyId, ns, dotsToNamespaces);
					CodeTypeReference codeTypeReference = new(NameFunc.CombineNamespaceWithClassName(ns, typeName));
					return Tuple.Create(codeTypeReference, description, true);
				}
				else if (op.RequestBody.Content.TryGetValue("application/json", out content))
				{
					if (content.Schema != null)
					{
						return Tuple.Create(com2CodeDom.PropertySchemaToCodeTypeReference(content.Schema, actionName, httpMethod + "Body"), description, true);
					}
				}
				else if (op.RequestBody.Content?.Count > 0) // with content but not supported
				{
					return Tuple.Create<CodeTypeReference, string, bool>(null, null, false);
				}
			}

			return null; //empty post
		}
	}
}
