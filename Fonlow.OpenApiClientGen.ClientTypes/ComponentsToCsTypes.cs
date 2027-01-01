using Fonlow.Poco2Client;
using Microsoft.OpenApi;
using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.Json.Nodes;
using Fonlow.OpenApiClientGen.ClientTypes;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	/// <summary>
	/// Create CS Types CodeDOM from OpenApiComponents
	/// </summary>
	public class ComponentsToCsTypes : ComponentsToTypesBase
	{
		public ComponentsToCsTypes(ISettings settings, CodeCompileUnit codeCompileUnit, CodeNamespace clientNamespace) : base(settings, codeCompileUnit, clientNamespace)
		{
			renamer = new CSharpRenamer();
		}

		readonly IRenamer renamer;

		protected override IRenamer Renamer => renamer;

		/// <summary>
		/// Save CS codes generated into a file.
		/// </summary>
		/// <param name="fileName"></param>
		public override void SaveCodeToFile(string fileName)
		{
			if (String.IsNullOrEmpty(fileName))
			{
				throw new ArgumentException("A valid filename is not defined.", nameof(fileName));
			}

			try
			{
				using MemoryStream stream = new();
				using StreamWriter writer = new(stream);
				WriteCode(writer);
				writer.Flush();
				stream.Position = 0;
				using StreamReader stringReader = new(stream);
				using StreamWriter fileWriter = new(fileName);
				string s = stringReader.ReadToEnd();
				fileWriter.Write(s.Replace("//;", ""));
			}
			catch (IOException e)
			{
				Trace.TraceWarning(e.Message);
			}
			catch (UnauthorizedAccessException e)
			{
				Trace.TraceWarning(e.Message);
			}
			catch (System.Security.SecurityException e)
			{
				Trace.TraceWarning(e.Message);
			}
		}

		/// <summary>
		/// Write code with C# CodeDOM
		/// </summary>
		/// <param name="writer"></param>
		protected override void WriteCode(TextWriter writer)
		{
			using CodeDomProvider provider = CodeDomProvider.CreateProvider("CSharp");
			CodeGeneratorOptions options = new() { BracingStyle = "C", IndentString = "\t" };
			provider.GenerateCodeFromCompileUnit(codeCompileUnit, writer, options);
		}

		/// <summary>
		/// The Id will be translated to proper C# type name and namespace if the YAML does support namespace in components.
		/// The namespace is extracted from refId if refId contains dots.
		/// </summary>
		/// <param name="item">Reference Id and its schema</param>
		public override void AddTypeToCodeDom(string refId, IOpenApiSchema schema)
		{
			if (refId == "BoundingBox")
			{
				Debug.WriteLine("aaa");
			}
			string ns = settings.DotsToNamespaces ? NameFunc.GetNamespaceOfClassName(refId) : settings.ClientNamespace;
			string currentTypeName = Renamer.RefineTypeName(refId, ns, settings.DotsToNamespaces);
			if (settings.UsePascalCase)
			{
				currentTypeName = currentTypeName.ToPascalCase();
			}

			RegisterSchemaRefIdToBeAdded(refId);

			var type = schema.Type;
			IList<IOpenApiSchema> allOfBaseTypeSchemaList = schema.AllOf; //maybe empty
			IList<JsonNode> enumTypeList = schema.Enum; //maybe empty
			bool isForClass = enumTypeList == null || enumTypeList.Count == 0;
			CodeTypeDeclaration typeDeclaration = null;

			CodeTypeDeclaration existingType = ComponentsHelper.FindTypeDeclarationInNamespaces(codeCompileUnit.Namespaces, currentTypeName, ns);
			if (existingType != null)
			{
				return;
			}

			if (isForClass)
			{
				if (schema.Properties?.Count > 0 || allOfBaseTypeSchemaList?.Count > 1)
				{
					typeDeclaration = AddTypeToClassNamespace(currentTypeName, ns);
					if (!type.HasValue && allOfBaseTypeSchemaList?.Count > 0)
					{
						if (allOfBaseTypeSchemaList[0] is not OpenApiSchemaReference { Reference.Id: { } baseSchemaId })
						{
							Trace.TraceWarning($"Not yet support Type {refId} having allOf[0] without Reference. Skipped.");
							RemoveRegisteredSchemaRefId(refId);
							return;
						}

						string baseTypeName = Renamer.RefineTypeName(baseSchemaId, ns); //pointing to parent class
						typeDeclaration.BaseTypes.Add(baseTypeName);

						if (allOfBaseTypeSchemaList.Count > 1)
						{
							var allOfPropertiesSchema = allOfBaseTypeSchemaList[1]; //the 2nd one points to properties of the derived type, while the 1st one points to the base type.
							AddProperties(typeDeclaration, allOfPropertiesSchema, currentTypeName, ns);
						}
					}

					CreateTypeDocComment(refId, schema, typeDeclaration);

					AddProperties(typeDeclaration, schema, currentTypeName, ns);

					if (settings.DecorateDataModelWithDataContract)
					{
						typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataContract", new CodeAttributeArgument("Namespace", new CodeSnippetExpression($"\"{settings.DataContractNamespace}\""))));
					}

					if (settings.DecorateDataModelWithSerializable)
					{
						typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.SerializableAttribute"));
					}
				}
				else if ((type & JsonSchemaType.Array) == JsonSchemaType.Array) // wrapper of array. Microsoft OpenApi library could not intepret this as type alias, so I have to register the alias myself.
				{
					IOpenApiSchema items = schema.Items;
					if (items is not OpenApiSchemaReference { Reference.Id: { } itemsRefId }) //Array type with casual schema
					{
						JsonSchemaType itemsType = (items?.Type ?? default) & ~JsonSchemaType.Null; //get the item type, ignoring nullability, or 0 if there isn't one.

						if (items?.Properties?.Count > 0) //casual member type definition in an array type
						{
							string newTypeName = currentTypeName + "Element";
							if (FindCodeTypeDeclarationInNamespaces(newTypeName, ns) == null)
							{
								AddTypeToCodeDom(newTypeName, items);//so add casual type recursively
								var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(newTypeName, settings.ArrayAs);
								TypeAliasDic.Add(refId, typeNameX);
								Trace.TraceInformation($"TypeAliasDic.Add({refId}, {typeNameX}) -- generated: {newTypeName}");
							}
						}
						else if (itemsType != default) // add type alias as something like "using Code_frequency_stat = int[];"
						{
							var clrType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(itemsType.GetJsonSchemaTypeString().ToLowerOrdinal(), items.Format);
							var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(clrType.Name, settings.ArrayAs);
							TypeAliasDic.Add(refId, typeNameX);
						}
						else
						{
							RemoveRegisteredSchemaRefId(refId);
							Trace.TraceWarning($"Not yet support array type with casual items type without reference and without casual properties: {refId}. Skipped.");
						}

						return;
					}

					string typeNs = settings.DotsToNamespaces ? NameFunc.GetNamespaceOfClassName(itemsRefId) : string.Empty;
					string itemsRefTypeName = Renamer.RefineTypeName(itemsRefId, typeNs, settings.DotsToNamespaces);
					CodeTypeDeclaration existing = FindCodeTypeDeclarationInNamespaces(itemsRefTypeName, typeNs);
					if (existing == null) //so process itemsRefId first before considering type alias
					{
						AddTypeToCodeDom(itemsRefId, FindSchema(itemsRefId));
						RemoveRegisteredSchemaRefId(itemsRefId);
					}

					//Array type with ref to the other type
					if (TypeAliasDic.TryGet(itemsRefId, out string arrayTypeAlias))
					{
						var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(arrayTypeAlias, settings.ArrayAs);
						TypeAliasDic.Add(refId, typeNameX);
						Trace.TraceInformation($"TypeAliasDic.Add({refId}, {typeNameX}) with existing ({itemsRefId}, {arrayTypeAlias})");
					}
					else
					{
						var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(itemsRefTypeName, settings.ArrayAs);
						TypeAliasDic.Add(refId, typeNameX);
						Trace.TraceInformation($"TypeAliasDic.Add({refId}, {typeNameX})");
					}
				}
				else if (type.HasValue && (type & JsonSchemaType.Object) != JsonSchemaType.Object)
				{
					Type clrType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(type.GetJsonSchemaTypeString().ToLowerOrdinal(), null);
					TypeAliasDic.Add(refId, clrType.FullName);
					Trace.TraceInformation($"TypeAliasDic.Add({refId}, {clrType.FullName}) -- clrType: {clrType.FullName}");
				}
				else if ((type & JsonSchemaType.Object) == JsonSchemaType.Object || !type.HasValue)//object alias without properties
				{
					var baseClassText = (schema.Properties == null || schema.Properties.Count==0 && schema.AdditionalProperties?.Type != null) ? $"System.Collections.Generic.Dictionary<string, {TypeRefHelper.PrimitiveSwaggerTypeToClrType(schema.AdditionalProperties?.Type.GetJsonSchemaTypeString().ToLowerOrdinal(), null)}>" : null;
					typeDeclaration = AddTypeToClassNamespace(currentTypeName, ns);
					if (baseClassText!=null)
					{
						typeDeclaration.BaseTypes.Add(baseClassText);
					};

					CreateTypeDocComment(refId, schema, typeDeclaration);

					if (settings.DecorateDataModelWithDataContract)
					{
						typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataContract", new CodeAttributeArgument("Namespace", new CodeSnippetExpression($"\"{settings.DataContractNamespace}\""))));
					}

					if (settings.DecorateDataModelWithSerializable)
					{
						typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.SerializableAttribute"));
					}
				}
				else
				{
					Trace.TraceInformation($"Type Alias {refId} for type {type} is skipped.");
					RemoveRegisteredSchemaRefId(refId);
					return;
				}

				if (typeDeclaration != null)
				{
					Trace.TraceInformation($"clientClass {currentTypeName} created for {refId}");
				}
				else
				{
					Trace.TraceInformation($"Candidate clientClass {currentTypeName} for {refId} is skipped");
				}
			}
			else //for enum
			{
				typeDeclaration = PodGenHelper.CreatePodClientEnum(ClientNamespace, currentTypeName);
				CreateTypeDocComment(refId, schema, typeDeclaration);
				AddEnumMembers(typeDeclaration, enumTypeList);

				if (settings.DecorateDataModelWithDataContract)
				{
					typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataContract", new CodeAttributeArgument("Namespace", new CodeSnippetExpression($"\"{settings.DataContractNamespace}\""))));
					//net 5.0 https://docs.microsoft.com/en-us/dotnet/standard/serialization/system-text-json-customize-properties#enums-as-strings
					if (settings.EnumToString)
					{
						if (settings.UseSystemTextJson)
						{
							//[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
							typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.Text.Json.Serialization.JsonConverter", new CodeAttributeArgument(new CodeSnippetExpression("typeof(System.Text.Json.Serialization.JsonStringEnumConverter)"))));
						}
						else
						{
							//[JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
							typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("Newtonsoft.Json.JsonConverter", new CodeAttributeArgument(new CodeSnippetExpression("typeof(Newtonsoft.Json.Converters.StringEnumConverter)"))));
						}
					}
				}

				if (settings.DecorateDataModelWithSerializable)
				{
					typeDeclaration.CustomAttributes.Add(new CodeAttributeDeclaration("System.SerializableAttribute"));
				}

				Trace.TraceInformation("client enum: " + currentTypeName);
			}

			RemoveRegisteredSchemaRefId(refId);
		}

		public override void AddEnumMembers(CodeTypeDeclaration typeDeclaration, IList<JsonNode> enumTypeList)
		{
			if (enumTypeList == null)
			{
				return;
			}

			int k = 0;
			foreach (JsonNode enumMember in enumTypeList)
			{
				string memberName;
				object initValue = k;
				CodeAttributeArgument valueArgument = null;

				if (enumMember is null || enumMember.IsJsonNullSentinel())
				{
					memberName = "_null";
				}
				else if (enumMember.GetValueKind() == JsonValueKind.String)
				{
					string text = enumMember.GetValue<string>();
					if (settings.UsePascalCase)
					{
						text = text.ToPascalCase();
					}

					memberName = Renamer.RefineEnumMemberName(text, settings);
					if (memberName != text || settings.EnumToString)
					{
						valueArgument = new CodeAttributeArgument("Value", new CodeSnippetExpression($"\"{text}\""));
					}
				}
				else if (enumMember.GetValueKind() == JsonValueKind.Number)
				{
					string raw = enumMember.ToJsonString();
					if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longValue))
					{
						memberName = Renamer.RefineEnumMemberName(longValue.ToString());
						initValue = longValue is >= int.MinValue and <= int.MaxValue ? (object)(int)longValue : longValue;
					}
					else
					{
						double doubleValue = double.Parse(raw, CultureInfo.InvariantCulture);
						memberName = Renamer.RefineEnumMemberName(doubleValue.ToString());
						initValue = double.IsInteger(doubleValue) ? (object)Convert.ToInt32(doubleValue) : doubleValue;
					}
				}
				else
				{
					throw new ArgumentException($"Not yet supported enumMember of {enumMember.GetValueKind()} with {typeDeclaration.Name}");
				}

				CodeMemberField clientField = new()
				{
					Name = memberName,
					InitExpression = new CodePrimitiveExpression(initValue),
				};

				if (settings.DecorateDataModelWithDataContract)
				{
					CodeAttributeDeclaration attribute = new("System.Runtime.Serialization.EnumMemberAttribute");
					if (valueArgument != null)
					{
						attribute.Arguments.Add(valueArgument);
					}

					clientField.CustomAttributes.Add(attribute);
				}

				typeDeclaration.Members.Add(clientField);
				k++;
			}
		}

		protected override void AddProperty(string refId, IOpenApiSchema propertySchema, CodeTypeDeclaration typeDeclaration, IOpenApiSchema schema, string currentTypeName, string ns)
		{
			string propertyName = Renamer.RefinePropertyName(refId);
			if (string.IsNullOrEmpty(propertyName))
			{
				throw new ArgumentException($"doggy refId: {refId}; currentTypeName: {currentTypeName}");
			}

			if (settings.UsePascalCase)
			{
				propertyName = propertyName.ToPascalCase();
			}

			if (propertyName == currentTypeName)
			{
				Trace.TraceWarning($"Property {propertyName} found with the same name of type {currentTypeName}, and it is renamed to {propertyName}1.");
				propertyName += "1";
			}

			if (!Char.IsLetter(propertyName[0]) && propertyName[0] != '_')
			{
				propertyName = "_" + propertyName;
			}

			bool propertyNameAdjusted = propertyName != refId;

			var primitivePropertyType = propertySchema.Type;
			bool isPrimitiveType = TypeRefHelper.IsPrimitiveTypeOfOA(primitivePropertyType.GetJsonSchemaTypeString().ToLowerOrdinal());
			bool isRequired = schema.Required != null && schema.Required.Contains(refId); //compare with the original key
			string defaultValue = GetDefaultValue(propertySchema);

			if (!string.IsNullOrEmpty(defaultValue) && settings.SpecialTokens != null) // for open ai and alike, with something like <|endoftext|>
			{
				if (settings.SpecialTokens.TryGetValue(defaultValue, out string found))
				{
					defaultValue = found;
				}
			}

			CodeMemberField clientProperty;

			if (primitivePropertyType == null)
			{
				if (propertySchema is OpenApiSchemaReference { Reference.Id: { } propertySchemaId })
				{
					string propertyTypeNs = settings.DotsToNamespaces ? NameFunc.GetNamespaceOfClassName(propertySchemaId) : string.Empty;
					string propertyTypeName = Renamer.RefineTypeName(propertySchemaId, propertyTypeNs, settings.DotsToNamespaces);
					string propertyTypeWithNs = NameFunc.CombineNamespaceWithClassName(propertyTypeNs, propertyTypeName);
					CodeTypeReference ctr = ComponentsHelper.TranslateTypeNameToClientTypeReference(propertyTypeWithNs);
					clientProperty = CreateProperty(ctr, propertyName, defaultValue); //C#
				}
				else if (propertySchema.OneOf?.Count > 0 && propertySchema.OneOf[0].Enum?.Count > 0) // for string enum
				{
					string[] enumMemberNames;
					try
					{
						enumMemberNames = GetStringsFromEnumList(propertySchema.OneOf[0].Enum);

						// It's also needed here to provide enums in correct case for the FindEnumDeclaration function
						if (settings.UsePascalCase)
						{
							for (var i = 0; i < propertySchema.OneOf[0].Enum?.Count; i++)
							{
								if (propertySchema.OneOf[0].Enum[i] is JsonValue value && value.TryGetValue(out string text))
								{
									propertySchema.OneOf[0].Enum[i] = JsonValue.Create(text.ToPascalCase());
								}
							}
							enumMemberNames = enumMemberNames.Select(e => e.ToPascalCase()).ToArray();
						}

					}
					catch (InvalidCastException ex)
					{
						throw new CodeGenOperationException($"When dealing with {propertyName} of {primitivePropertyType}, error: {ex.Message}");
					}

					CodeTypeDeclaration existingDeclaration = FindEnumDeclaration(enumMemberNames);
					if (existingDeclaration != null)
					{
						string existingTypeName = existingDeclaration.Name;
						CodeTypeReference enumReference = TypeRefHelper.TranslateToClientTypeReference(existingTypeName);
						clientProperty = CreateProperty(enumReference, propertyName, String.IsNullOrEmpty(defaultValue) ? null : enumReference.BaseType + "." + Renamer.RefineEnumValue(defaultValue));
					}
					else
					{
						clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, ns ?? settings.ClientNamespace, defaultValue, !isRequired || propertySchema.IsNullable());
					}
				}
				else
				{
					if (propertySchema.Enum?.Count > 0) //for casual enum along with defaultValue
					{
						clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, ns ?? settings.ClientNamespace, defaultValue, !isRequired || propertySchema.IsNullable());
					}
					else
					{
						Tuple<CodeTypeReference, bool> r = CreateCodeTypeReferenceSchemaOf(propertySchema, currentTypeName, refId);
						bool isClass = r.Item2;
						if ((!settings.DisableSystemNullableByDefault && !isRequired || propertySchema.IsNullable()) && !isClass)
						{
							clientProperty = CreateNullableProperty(r.Item1, propertyName);
						}
						else if (isClass && propertySchema.IsNullable() && settings.UseNullableReferenceType) //vimeo yaml declares a reference type as nullable.
						{
							clientProperty = CreateNullableProperty(r.Item1, propertyName);
						}
						else
						{
							clientProperty = CreateProperty(r.Item1, propertyName, defaultValue); //defaultValue could be enum
						}
					}
				}
			}
			else
			{
				if ((primitivePropertyType & JsonSchemaType.Array) == JsonSchemaType.Array) // for array property
				{
					CodeTypeReference arrayCodeTypeReference;
					var foundCodeTypeDeclaration = FindCodeTypeDeclarationInNamespaces(currentTypeName, ns);
					string n;
					if (foundCodeTypeDeclaration == null)
					{
						Tuple<CodeTypeReference, string> r = CreateArrayCodeTypeReference(propertySchema, typeDeclaration.Name, propertyName, currentTypeName, ns);
						arrayCodeTypeReference = r.Item1;
						n = String.IsNullOrEmpty(r.Item2) ? propertyName : r.Item2;
					}
					else
					{
						if (propertySchema is OpenApiSchemaReference { Reference.Id: { } aliasSchemaId }
							&& TypeAliasDic.TryGet(aliasSchemaId, out string aliasTypeName))
						{
							arrayCodeTypeReference = new CodeTypeReference(aliasTypeName);
							n = propertyName;
						}
						else if (propertySchema.Items?.OneOf?.Count > 0)
						{
							arrayCodeTypeReference = new CodeTypeReference("System.Object[]");
							n = propertyName;
						}
						else
						{
							Tuple<CodeTypeReference, string> r = CreateArrayCodeTypeReference(propertySchema, typeDeclaration.Name, propertyName, currentTypeName, ns);
							arrayCodeTypeReference = r.Item1;
							n = String.IsNullOrEmpty(r.Item2) ? propertyName : r.Item2;
						}
					}

					clientProperty = CreateProperty(arrayCodeTypeReference, n, defaultValue);
				}
				else if ((propertySchema.Enum == null || propertySchema.Enum.Count == 0)
					&& propertySchema is OpenApiSchemaReference
					&& !isPrimitiveType) // for complex type
				{
					CodeTypeReference complexCodeTypeReference = CreateComplexCodeTypeReference(propertySchema);
					clientProperty = CreateProperty(complexCodeTypeReference, propertyName, defaultValue);
				}
				else if (propertySchema is not OpenApiSchemaReference && propertySchema.Properties?.Count > 0) // for casual type
				{
					var casualTypeName = settings.PrefixWithTypeName ? currentTypeName + Renamer.RefinePropertyName(propertyName) : Renamer.RefinePropertyName(propertyName);
					CodeTypeDeclaration found = FindCodeTypeDeclarationInNamespaces(casualTypeName, null); //It could happen when generating sync and async functions in C#
					if (found == null)
					{
						CodeTypeDeclaration casualTypeDeclaration = AddTypeToClassNamespace(casualTypeName, null);//stay with the namespace of the host class
						AddProperties(casualTypeDeclaration, propertySchema, casualTypeName, null);
					}

					CodeTypeReference ctr = TypeRefHelper.TranslateToClientTypeReference(casualTypeName);
					clientProperty = CreateProperty(ctr, propertyName, defaultValue);
				}
				else if ((primitivePropertyType & JsonSchemaType.Object) == JsonSchemaType.Object && propertySchema.AdditionalProperties != null) // for dictionary
				{
					CodeTypeReference dicKeyTypeRef = TypeRefHelper.TranslateToClientTypeReference(typeof(string)); //JSON object property names are always strings. OpenAPI's additionalProperties describes only the values of the map.
					CodeTypeReference dicValueTypeRef;
					IOpenApiSchema valueSchema = propertySchema.AdditionalProperties;
					if (valueSchema.Properties is not { Count: > 0 } //not casual type
						&& valueSchema is not OpenApiSchemaReference // not complex type
						&& valueSchema.Items == null // not casual array type
						&& (valueSchema.Type & ~JsonSchemaType.Null) is null or JsonSchemaType.Object //the value schema has no type, or its type is object (ignoring nullability)
					) 
					{
						dicValueTypeRef = new CodeTypeReference(typeof(object));
					}
					else
					{
						dicValueTypeRef = PropertySchemaToCodeTypeReference(propertySchema.AdditionalProperties, typeDeclaration.Name, propertyName);
					}

					CodeTypeReference dicCtr = new(typeof(Dictionary<,>).FullName, dicKeyTypeRef, dicValueTypeRef);
					clientProperty = CreateProperty(dicCtr, propertyName, null);
				}
				else if (propertySchema.Enum?.Count > 0 && primitivePropertyType == JsonSchemaType.String) // for string enum
				{
					string[] enumMemberNames;
					try
					{
						enumMemberNames = GetStringsFromEnumList(propertySchema.Enum);

						if (settings.UsePascalCase)
						{
							for (var i = 0; i < propertySchema.Enum?.Count; i++)
							{
								if (propertySchema.Enum[i] is JsonValue value && value.TryGetValue(out string text))
								{
									propertySchema.Enum[i] = JsonValue.Create(text.ToPascalCase());
								}
							}
							enumMemberNames = enumMemberNames.Select(e => e.ToPascalCase()).ToArray();
						}

					}
					catch (InvalidCastException ex)
					{
						throw new CodeGenOperationException($"When dealing with {propertyName} of {primitivePropertyType}, error: {ex.Message}");
					}

					CodeTypeDeclaration existingDeclaration = FindEnumDeclaration(enumMemberNames);
					if (existingDeclaration != null)
					{
						string existingTypeName = existingDeclaration.Name;
						CodeTypeReference enumReference = TypeRefHelper.TranslateToClientTypeReference(existingTypeName);
						clientProperty = CreateProperty(enumReference, propertyName, String.IsNullOrEmpty(defaultValue) ? null : enumReference.BaseType + "." + Renamer.RefineEnumValue(defaultValue));
					}
					else
					{
						clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, ns ?? settings.ClientNamespace, defaultValue, !isRequired || propertySchema.IsNullable());
					}
				}
				else if (propertySchema.Enum == null || propertySchema.Enum.Count == 0) // for primitive type
				{
					Type simpleType;
					bool isDateOnly = false;
					if (primitivePropertyType == JsonSchemaType.String && propertySchema.Format == "date" && !settings.DateToDateOnly)
					{
						simpleType = typeof(DateTimeOffset);
						isDateOnly = true;
					}
					else if (primitivePropertyType == JsonSchemaType.String && propertySchema.Format == "uuid" && settings.UseGuid)
					{
						simpleType = typeof(Guid);
					}
					else
					{
						simpleType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(primitivePropertyType.GetJsonSchemaTypeString().ToLowerOrdinal(), propertySchema.Format);
					}

					if ((!settings.DisableSystemNullableByDefault && !isRequired || propertySchema.IsNullable()) && !simpleType.IsClass) //C#
					{
						clientProperty = CreateNullableProperty(propertyName, simpleType, settings, propertySchema.IsNullable());
					}
					else if (propertySchema.IsNullable() && simpleType.IsClass && settings.UseNullableReferenceType)
					{
						clientProperty = CreateNullableProperty(propertyName, simpleType, settings, propertySchema.IsNullable());
					}
					else
					{
						clientProperty = CreateProperty(propertyName, simpleType, defaultValue);
					}

					if (isDateOnly)
					{
						clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.ComponentModel.DataAnnotations.DataTypeAttribute", new CodeAttributeArgument(new CodeSnippetExpression("System.ComponentModel.DataAnnotations.DataType.Date"))));
					}
				}
				else if (primitivePropertyType != JsonSchemaType.String && TypeAliasDic.TryGet(primitivePropertyType.GetJsonSchemaTypeString().ToLowerOrdinal(), out string aliasTypeName)) //check TypeAliasDic
				{
					CodeTypeReference r = new(aliasTypeName);
					clientProperty = CreateProperty(r, propertyName, defaultValue);
				}
				else if (propertySchema is OpenApiSchemaReference)
				{
					CodeTypeReference complexCodeTypeReference = CreateComplexCodeTypeReference(propertySchema);
					clientProperty = CreateProperty(complexCodeTypeReference, propertyName, String.IsNullOrEmpty(defaultValue) ? null : complexCodeTypeReference.BaseType + "." + defaultValue);
				}
				else // for casual enum
				{
					clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, ns ?? settings.ClientNamespace, defaultValue, !isRequired || propertySchema.IsNullable());
				}
			}

			if (isRequired)
			{
				clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.ComponentModel.DataAnnotations.Required"));
			}

			if (settings.DecorateDataModelWithDataContract)
			{
				if (propertyNameAdjusted)
				{
					string originalPropertyName = refId;
					clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataMember", new CodeAttributeArgument("Name", new CodeSnippetExpression($"\"{originalPropertyName}\""))));
				}
				else
				{
					clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataMember"));
				}
			}

			if (settings.DataAnnotationsEnabled) //C#
			{
				AddValidationAttributes(propertySchema, clientProperty);
			}

			if (settings.DecorateDataModelWithPropertyName) //C#
			{
				string originalPropertyName = refId;
				if (settings.UseSystemTextJson)
				{
					//[System.Text.Json.Serialization.JsonPropertyName("name")]
					clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.Text.Json.Serialization.JsonPropertyName", new CodeAttributeArgument(new CodeSnippetExpression($"\"{originalPropertyName}\""))));
				}
				else
				{
					//[Newtonsoft.Json.JsonProperty(PropertyName = "name")]
					clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("Newtonsoft.Json.JsonProperty", new CodeAttributeArgument("PropertyName", new CodeSnippetExpression($"\"{originalPropertyName}\""))));
				}
			}

			CreateMemberDocComment(refId, propertySchema, clientProperty, schema);
			typeDeclaration.Members.Add(clientProperty);
		}

		CodeMemberField GenerateCasualEnumForProperty(IOpenApiSchema propertySchema, string typeDeclarationName, string propertyName, string ns, string defaultValue, bool isNullable)
		{
			Tuple<CodeTypeReference, CodeTypeDeclaration> r = GenerateCasualEnum(propertySchema, typeDeclarationName, propertyName, ns);
			if (r.Item2 != null)
			{
				if (settings.DecorateDataModelWithDataContract) // C# specific
				{
					r.Item2.CustomAttributes.Add(new CodeAttributeDeclaration("System.Runtime.Serialization.DataContract", new CodeAttributeArgument("Namespace", new CodeSnippetExpression($"\"{settings.DataContractNamespace}\""))));

					if (settings.EnumToString)
					{
						if (settings.UseSystemTextJson)
						{
							//[System.Text.Json.Serialization.JsonConverter(typeof(System.Text.Json.Serialization.JsonStringEnumConverter))]
							r.Item2.CustomAttributes.Add(new CodeAttributeDeclaration("System.Text.Json.Serialization.JsonConverter", new CodeAttributeArgument(new CodeSnippetExpression("typeof(System.Text.Json.Serialization.JsonStringEnumConverter)"))));

						}
						else
						{
							//[JsonConverter(typeof(Newtonsoft.Json.Converters.StringEnumConverter))]
							r.Item2.CustomAttributes.Add(new CodeAttributeDeclaration("JsonConverter", new CodeAttributeArgument(new CodeSnippetExpression("typeof(Newtonsoft.Json.Converters.StringEnumConverter)"))));
						}
					}
				}

				if (settings.DecorateDataModelWithSerializable)
				{
					r.Item2.CustomAttributes.Add(new CodeAttributeDeclaration("System.SerializableAttribute"));
				}
			}

			return isNullable ? CreateNullableProperty(r.Item1, propertyName)
				: CreateProperty(r.Item1, propertyName,
				defaultValue == null ? null : (r.Item2 == null ? "" : r.Item2.Name + "." + Renamer.RefineEnumValue(defaultValue)));
		}

		string GetDefaultValue(IOpenApiSchema s)
		{
			JsonNode node = s.Default;
			if (node is null || node.IsJsonNullSentinel())
			{
				return null;
			}

			bool isEnum = s.Enum?.Count > 0;
			JsonValueKind kind = node.GetValueKind();

			if (kind == JsonValueKind.String)
			{
				string text = node.GetValue<string>();
				if (isEnum)
				{
					return Renamer.RefineEnumValue(text);
				}

				//Sometimes people make a number default with value string. And this mistake seems common. Better to tolerate.
				if ((s.Type & ~JsonSchemaType.Null) == JsonSchemaType.String) //the schema's type is string, or string or null.
				{
					// Handle a blank default date/date-time otherwise the code generated is invalid
					if (s.Format is "date" or "date-time" && string.IsNullOrEmpty(text))
					{
						return null;
					}

					return "\"" + EscapeString(text) + "\"";
				}

				if (s.AllOf is { Count: > 0 } && s.AllOf[0] is OpenApiSchemaReference { Reference.Id: { } typeRef }) //the schema's first allOf entry is a $ref with an ID, and it captures that ID in typeRef
				{
					var refinedTypeName = Renamer.RefineTypeName(typeRef, "");
					return $"{refinedTypeName}.{Renamer.RefineEnumValue(text)}";
				}

				//the first anyOf option is a string type, and text isn't already wrapped in quotes (or at least doesn't start with one)
				if (s.AnyOf is { Count: > 0 }
					&& (s.AnyOf[0].Type & ~JsonSchemaType.Null) == JsonSchemaType.String
					&& !text.StartsWith('"'))
				{
					return "\"" + EscapeString(text) + "\"";
				}

				return text;
			}

			if (kind is JsonValueKind.True or JsonValueKind.False)
			{
				return kind == JsonValueKind.True ? "true" : "false";
			}

			if (kind == JsonValueKind.Number)
			{
				string raw = node.ToJsonString();
				if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longValue))
				{
					string integerText = longValue.ToString(CultureInfo.InvariantCulture);
					if (isEnum)
					{
						return Renamer.RefineEnumValue(integerText);
					}

					return s.Format == "float" ? integerText + "F" : integerText;
				}

				string number = double.Parse(raw, CultureInfo.InvariantCulture).ToString(CultureInfo.InvariantCulture);
				return s.Format == "float" ? number + "F" : number;
			}

			Trace.TraceWarning($"Default of JSON kind {kind} is not yet supported.");
			return null;
		}

		static void AddDescriptionAsSummaryDocComments(CodeCommentStatementCollection comments, string description)
		{
			if (description != null && comments != null)
			{
				comments.Add(new CodeCommentStatement("<summary>", true));
				comments.Add(new CodeCommentStatement(description, true));
				comments.Add(new CodeCommentStatement("</summary>", true));
			}
		}

		static void AddLinesAsSummaryDocComments(CodeCommentStatementCollection comments, IList<string> ss)
		{
			if (ss is { Count: > 0 } && comments != null)
			{
				comments.Add(new CodeCommentStatement("<summary>", true));
				foreach (string s in ss)
				{
					comments.Add(new CodeCommentStatement(s, true));
				}

				comments.Add(new CodeCommentStatement("</summary>", true));
			}
		}

		protected override void CreateTypeDocComment(string refId, IOpenApiSchema typeSchema, CodeTypeMember typeDeclaration)
		{
			string typeComment = typeSchema.Description;
			if (String.IsNullOrEmpty(typeComment))
			{
				return;
			}

			AddDescriptionAsSummaryDocComments(typeDeclaration.Comments, typeComment);

		}

		static CodeMemberField CreateNullableProperty(string propertyName, Type type, ISettings settings, bool propertyNullable = false)
		{
			//if (!propertyNullable && !settings.UseNullableValueType)
			//{
			//	Debug.Assert(type.IsValueType);
			//}

			// This is a little hack. Since you cant create auto properties in CodeDOM,
			//  we make the getter and setter part of the member name.
			// This leaves behind a trailing semicolon that we comment out.
			//  Later, we remove the commented out semicolons.
			string memberName = propertyName + " { get; set; }//";

			var typeName = settings.UseNullableQuestionMark ? $"{type.FullName}?" : $"System.Nullable<{type.FullName}>";
			//c# 8.0 - compat for types that don't support nullable and openapi is set to nullable and not using UseCSharpNullable
			//i.e: OpenapiDirectoryTests Test_randommer, Test_vimeo and Test_wheretocredit
			if (propertyNullable)
			{
				if (typeof(String) == type)
				{
					typeName = $"{type.FullName}?";
				}
			}

			CodeMemberField result = new(typeName, memberName)
			{
				Attributes = MemberAttributes.Public | MemberAttributes.Final,
			};
			return result;
		}

		CodeMemberField CreateNullableProperty(CodeTypeReference codeTypeReference, string propertyName)
		{
			// This is a little hack. Since you cant create auto properties in CodeDOM,
			//  we make the getter and setter part of the member name.
			// This leaves behind a trailing semicolon that we comment out.
			//  Later, we remove the commented out semicolons.
			string memberName = propertyName + " { get; set; }//";

			CodeMemberField result = new(settings.UseNullableQuestionMark ? $"{codeTypeReference.BaseType}?" : $"System.Nullable<{codeTypeReference.BaseType}>", memberName)
			{
				Attributes = MemberAttributes.Public | MemberAttributes.Final
			};
			return result;
		}

		CodeMemberField CreateProperty(string propertyName, Type type, string defaultValue)
		{
			// This is a little hack. Since you cant create auto properties in CodeDOM,
			//  we make the getter and setter part of the member name.
			// This leaves behind a trailing semicolon that we comment out.
			//  Later, we remove the commented out semicolons.
			string memberName = propertyName + (defaultValue == null || !settings.DataAnnotationsEnabled ? " { get; set; }//" : $" {{ get; set; }} = {defaultValue};//");

			CodeMemberField result = new() { Type = TypeRefHelper.TranslateToClientTypeReference(type), Name = memberName };
			result.Attributes = MemberAttributes.Public | MemberAttributes.Final;

			if (!String.IsNullOrEmpty(defaultValue))
			{
				result.CustomAttributes.Add(new CodeAttributeDeclaration("System.ComponentModel.DefaultValue", new CodeAttributeArgument(new CodeSnippetExpression(defaultValue))));
			}

			return result;
		}

		CodeMemberField CreateProperty(CodeTypeReference codeTypeReference, string propertyName, string defaultValue)
		{
			string memberName = propertyName + (defaultValue == null || !settings.DataAnnotationsEnabled ? " { get; set; }//" : $" {{ get; set; }} = {defaultValue};//");

			CodeMemberField result = new(codeTypeReference, memberName)
			{
				Attributes = MemberAttributes.Public | MemberAttributes.Final
			};

			if (!String.IsNullOrEmpty(defaultValue))
			{
				result.CustomAttributes.Add(new CodeAttributeDeclaration("System.ComponentModel.DefaultValue", new CodeAttributeArgument(new CodeSnippetExpression(defaultValue))));
			}

			return result;
		}

		/// <summary>
		/// Add Type as class.
		/// </summary>
		/// <param name="typeName"></param>
		/// <param name="ns"></param>
		/// <returns></returns>
		public override CodeTypeDeclaration AddTypeToClassNamespace(string typeName, string ns)
		{
			if (String.IsNullOrEmpty(ns))
			{
				return PodGenHelper.CreatePodClientClass(ClientNamespace, typeName);
			}
			else
			{
				CodeNamespace foundNamespace = ClassNamespaces.Find(d => d.Name == ns);
				if (foundNamespace == null)
				{
					foundNamespace = AddNamespaceDeclarationIfNotExist(ns);

				}

				return PodGenHelper.CreatePodClientClass(foundNamespace, typeName);
			}
		}

		protected override void AddValidationAttributes(IOpenApiSchema fieldSchema, CodeMemberField memberField)
		{
			base.AddValidationAttributes(fieldSchema, memberField);

			if (!string.IsNullOrEmpty(fieldSchema.Pattern))
			{
				var escapedPattern = fieldSchema.Pattern.Replace("\"", "\"\"").Replace("\\0", "0o"); //https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Errors/Deprecated_octal
																									 //openapi-directory\APIs\amazonaws.com\AWSMigrationHub\2017-05-31 has the deprecated expression of octal
				var ps = $"@\"{escapedPattern}\"";
				CodeSnippetExpression patternTextExpression = new(ps);
				CodeAttributeDeclaration pa = new("System.ComponentModel.DataAnnotations.RegularExpressionAttribute", new CodeAttributeArgument(patternTextExpression));
				memberField.CustomAttributes.Add(pa);
			}
		}

		void AddTypeAlias(string typeName, string alias)
		{
			ClientNamespace.Imports.Add(new CodeNamespaceImport($"{typeName} = {alias}"));
		}

		protected override string[] GetStringsFromEnumList(IList<JsonNode> enumList)
		{
			if (enumList == null || enumList.Count == 0)
			{
				return Array.Empty<string>();
			}
			;

			return enumList.Select(d =>
			{
				if (d is null || d.IsJsonNullSentinel())
				{
					return "null";
				}

				if (d is JsonValue value && value.TryGetValue(out string text))
				{
					return text;
				}

				var c =enumList.Count;

				throw new CodeGenOperationException("Mixed up enum.");
			}).ToArray();
		}

		protected override void CreateMemberDocComment(string refId, IOpenApiSchema memberSchema, CodeMemberField propertyField, IOpenApiSchema modelSchema)
		{
			string typeComment = memberSchema.Description;
			if (settings.DataAnnotationsToComments)
			{
				var ss = ComponentsHelper.GetCommentsFromAnnotations(memberSchema, refId, modelSchema);
				if (!String.IsNullOrEmpty(typeComment))
				{
					ss.Insert(0, typeComment);
				}

				if (memberSchema.Type?.HasFlag(JsonSchemaType.Array) == true && memberSchema.Items?.OneOf?.Count > 0)
				{
					var typeList = memberSchema.Items.OneOf.Select(d => (d as OpenApiSchemaReference)?.Reference.Id);
					var typeListText = string.Join(", ", typeList);
					ss.Add("Array member types: " + typeListText);
				}

				AddLinesAsSummaryDocComments(propertyField.Comments, ss);
			}
			else
			{
				AddDescriptionAsSummaryDocComments(propertyField.Comments, typeComment);
			}
		}

		protected override string CreateTypeTextForArrayContainingMultipleTypes(IList<IOpenApiSchema> list)
		{
			return "System.Object";
		}
	}

}
