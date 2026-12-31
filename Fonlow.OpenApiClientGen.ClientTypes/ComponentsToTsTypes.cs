using Fonlow.Poco2Client;
using Fonlow.Reflection;
using Fonlow.TypeScriptCodeDom;
using Microsoft.OpenApi;
using System;
using System.CodeDom;
using System.CodeDom.Compiler;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	/// <summary>
	/// POCO to TypeScript interfaces generator. Create TypeScriptCodeDom CodeDOM and output TS codes, with TypeScript CodeDOM provider
	/// </summary>
	public class ComponentsToTsTypes : ComponentsToTypesBase
	{
		readonly JSOutput jsOutput;
		public ComponentsToTsTypes(ISettings settings, JSOutput jsOutput, CodeCompileUnit codeCompileUnit, CodeNamespace clientNamespace) : base(settings, codeCompileUnit, clientNamespace)
		{
			this.jsOutput = jsOutput;
			renamer = new TypeScriptRenamer();
			dotNetTypeCommentDic = DotNetTypeCommentGenerator.Get();
		}

		readonly IRenamer renamer;

		readonly IDictionary<Type, string> dotNetTypeCommentDic;

		protected override IRenamer Renamer => renamer;

		/// <summary>
		/// Save TypeScript codes generated into a file.
		/// </summary>
		/// <param name="fileName"></param>
		public override void SaveCodeToFile(string fileName)
		{
			if (String.IsNullOrEmpty(fileName))
			{
				throw new ArgumentException("A valid TypeScript filename is not defined.", nameof(fileName));
			}

			try
			{
				using StreamWriter writer = new(fileName);
				WriteCode(writer);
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
		/// Write code with TypeScript CodeDOM
		/// </summary>
		/// <param name="writer"></param>
		protected override void WriteCode(TextWriter writer)
		{
			using var provider = new TypeScriptCodeProvider(new Fonlow.TypeScriptCodeDom.TsCodeGenerator(CreateCodeObjectHelper(jsOutput.AsModule)));
			CodeGeneratorOptions options = new() { BracingStyle = "JS", IndentString = "\t" };
			provider.GenerateCodeFromCompileUnit(codeCompileUnit, writer, options);
		}

		static CodeObjectHelper CreateCodeObjectHelper(bool asModule)
		{
			return new CodeObjectHelper(asModule);
		}

		public override void AddTypeToCodeDom(string refId, IOpenApiSchema schema)
		{
			var ns = settings.DotsToNamespaces ? NameFunc.GetNamespaceOfClassName(refId) : settings.ClientNamespace;
			var currentTypeName = Renamer.RefineTypeName(refId, ns, settings.DotsToNamespaces);

			RegisterSchemaRefIdToBeAdded(refId);

			var type = schema.Type;
			IList<IOpenApiSchema> allOfBaseTypeSchemaList = schema.AllOf; //maybe empty
			var enumTypeList = schema.Enum; //maybe empty
			bool isForClass = enumTypeList == null || enumTypeList.Count == 0;
			CodeTypeDeclaration typeDeclaration = null;

			CodeTypeDeclaration existingType = ComponentsHelper.FindTypeDeclarationInNamespaces(codeCompileUnit.Namespaces, currentTypeName, ns);
			if (existingType != null)
			{
				return;
			}

			if (isForClass)
			{
				if (schema.Properties?.Count > 0 || (schema.Properties?.Count == 0 && allOfBaseTypeSchemaList?.Count > 1))
				{
					if (FindCodeTypeDeclarationInNamespaces(currentTypeName, ns) != null)
					{
						return;
					}

					typeDeclaration = AddTypeToClassNamespace(currentTypeName, ns);
					if (!type.HasValue && allOfBaseTypeSchemaList.Count > 0)
					{
						var allOfRef = allOfBaseTypeSchemaList[0];
						if (allOfRef is not OpenApiSchemaReference { Reference.Id: { } baseSchemaId })
						{
							Trace.TraceWarning($"Not yet support Type {refId} having allOf[0] without Reference. Skipped.");
							RemoveRegisteredSchemaRefId(refId);
							return;
						}

						string baseTypeName = Renamer.RefineTypeName(baseSchemaId, ns); //pointing to parent class
						typeDeclaration.BaseTypes.Add(baseTypeName);

						if (allOfBaseTypeSchemaList.Count > 1)
						{
							var allOfProperteisSchema = allOfBaseTypeSchemaList[1]; //the 2nd one points to properties of the derived type, while the 1st one points to the base type.
							AddProperties(typeDeclaration, allOfProperteisSchema, currentTypeName, ns);
						}
					}

					CreateTypeDocComment(refId, schema, typeDeclaration);

					AddProperties(typeDeclaration, schema, currentTypeName, ns);
				}
				else if (type ==  JsonSchemaType.Array) // wrapper of array
				{
					IOpenApiSchema items = schema.Items;
					if (items is not OpenApiSchemaReference { Reference.Id: { } itemsRefId }) //Array type with casual schema
					{
						JsonSchemaType itemsType = (items?.Type ?? default) & ~JsonSchemaType.Null;

						if (items?.Properties?.Count > 0) //casual member type definition in an array type
						{
							var newTypeName = currentTypeName + "Element";
							if (FindCodeTypeDeclarationInNamespaces(newTypeName, ns) == null)
							{
								AddTypeToCodeDom(newTypeName, items);//so add casual type recursively
								TypeAliasDic.Add(refId, $"{newTypeName}[]");
								Trace.TraceInformation($"TypeAliasDic.Add({refId}, {newTypeName}[]) -- generated: {newTypeName}");
							}
						}
						else if (itemsType != default)
						{
							string itemsTypeName = itemsType.ToString().ToLowerOrdinal();
							if (TypeAliasDic.TryGet(itemsTypeName, out string itemsTypeAlias))
							{
								TypeAliasDic.Add(refId, $"{itemsTypeAlias}[]");
							}
							else
							{
								var typeNameX = TypeRefHelper.PrimitiveSwaggerTypeToTsType(itemsTypeName, items.Format);
								TypeAliasDic.Add(refId, $"{typeNameX}[]");
							}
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
					var existing = FindCodeTypeDeclarationInNamespaces(itemsRefTypeName, typeNs);
					if (existing == null) //so process itemsRefId first before considering type alias
					{
						AddTypeToCodeDom(itemsRefId, FindSchema(itemsRefId)); // add type recursively
						RemoveRegisteredSchemaRefId(itemsRefId);
					}

					//Array type with ref to the other type
					if (TypeAliasDic.TryGet(itemsRefId, out string arrayTypeAlias))
					{
						var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(arrayTypeAlias, ArrayAsIEnumerableDerived.Array);
						TypeAliasDic.Add(refId, typeNameX);
						Trace.TraceInformation($"TypeAliasDic.Add({refId}, {arrayTypeAlias}[]) with existing ({itemsRefId}, {arrayTypeAlias})");
					}
					else
					{
						var typeNameX = TypeRefHelper.ArrayAsIEnumerableDerivedToType(itemsRefTypeName, settings.ArrayAs);
						TypeAliasDic.Add(refId, typeNameX);
						Trace.TraceInformation($"TypeAliasDic.Add({refId}, {itemsRefId}[])");
					}
				}
				else if (type != JsonSchemaType.Object && type.HasValue)
				{
					var clrType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(type.Value.ToString().ToLowerOrdinal(), null);
					TypeAliasDic.Add(refId, clrType.FullName);
					Trace.TraceInformation($"TypeAliasDic.Add({refId}, {clrType.FullName}) -- clrType: {clrType.FullName}");
				}
				else if (type == JsonSchemaType.Object || !type.HasValue)//object alias without properties
				{
					typeDeclaration = AddTypeToClassNamespace(currentTypeName, ns);
					CreateTypeDocComment(refId, schema, typeDeclaration);
				}
				else
				{
					Trace.TraceInformation($"Type Alias {refId} for type {type} is skipped.");
					RemoveRegisteredSchemaRefId(refId);
					return;
				}

				if (typeDeclaration != null)
				{
					Trace.TraceInformation($"TS clientClass {currentTypeName} created for {refId}");
				}
				else
				{
					Trace.TraceInformation($"TS Candidate clientClass {currentTypeName} for {refId} is skipped");
				}
			}
			else //for enum
			{
				typeDeclaration = PodGenHelper.CreatePodClientEnum(ClientNamespace, currentTypeName);
				CreateTypeDocComment(refId, schema, typeDeclaration);
				AddEnumMembers(typeDeclaration, enumTypeList);
				Trace.TraceInformation("TS client enum: " + currentTypeName);
			}

			RemoveRegisteredSchemaRefId(refId);
		}

		protected override void AddProperty(string refId, IOpenApiSchema propertySchema, CodeTypeDeclaration typeDeclaration, IOpenApiSchema schema, string currentTypeName, string ns)
		{
			var isKeyNameValidTsPropertyName = NameFunc.IsKeyNameValidTsPropertyName(refId);
			string propertyName = isKeyNameValidTsPropertyName ? refId : $"'{refId}'";
			string refinedPropertyName = isKeyNameValidTsPropertyName ? refId : Renamer.RefinePropertyName(refId);
			if (propertyName == currentTypeName)
			{
				Trace.TraceWarning($"Property {propertyName} found with the same name of type {currentTypeName}, and it is renamed to {propertyName}1.");
				propertyName += "1";
			}

			//if (!Char.IsLetter(propertyName[0]) && propertyName[0] != '_') no need to do this because it has been quoted.
			//{
			//	propertyName = "_" + propertyName;
			//}

			//bool propertyNameAdjusted = propertyName != refId;

			string primitivePropertyType = propertySchema.Type?.ToString().ToLowerOrdinal();
			bool isPrimitiveType = TypeRefHelper.IsPrimitiveTypeOfOA(primitivePropertyType);
			bool isRequired = schema.Required!= null && schema.Required.Contains(refId); //compare with the original key
			CodeMemberField clientProperty;

			if (String.IsNullOrEmpty(primitivePropertyType))
			{
				if (propertySchema is OpenApiSchemaReference)
				{
					string propertyTypeNs = settings.DotsToNamespaces ? NameFunc.GetNamespaceOfClassName(propertySchema.GetRefId()) : string.Empty;
					string propertyTypeName = Renamer.RefineTypeName(propertySchema.GetRefId(), propertyTypeNs, settings.DotsToNamespaces);
					string propertyTypeWithNs = NameFunc.CombineNamespaceWithClassName(propertyTypeNs, propertyTypeName);
					CodeTypeReference ctr = ComponentsHelper.TranslateTypeNameToClientTypeReference(propertyTypeWithNs);
					clientProperty = CreateProperty(ctr, propertyName, isRequired); //TS
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else
				{
					if (propertySchema.Enum?.Count > 0) //for casual enum
					{
						clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, refId, ns, isRequired);
						SetClientPropertyTypeInfo(clientProperty, false, false);
					}
					else
					{
						var r = CreateCodeTypeReferenceSchemaOf(propertySchema, currentTypeName, refId);
						clientProperty = CreateProperty(r.Item1, propertyName, isRequired);
						SetClientPropertyTypeInfo(clientProperty, r.Item2, false);
					}
				}
			}
			else
			{
				if (primitivePropertyType == "array") // for array
				{
					//var r = CreateArrayCodeTypeReference(propertySchema, typeDeclaration.Name, propertyName, currentTypeName, ns);
					//CodeTypeReference arrayCodeTypeReference = r.Item1;
					//var n = String.IsNullOrEmpty(r.Item2) ? propertyName : r.Item2;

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
						if (TypeAliasDic.TryGet(propertySchema.GetRefId(), out string aliasTypeName))
						{
							arrayCodeTypeReference = new CodeTypeReference(aliasTypeName);
							n = propertyName;
						}
						else if (propertySchema.Items?.OneOf.Count > 0)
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


					clientProperty = CreateProperty(arrayCodeTypeReference, n, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, true);
				}
				else if ((propertySchema == null || (propertySchema.Enum?.Count == 0) && propertySchema is OpenApiSchemaReference && !isPrimitiveType)) // for complex type
				{
					CodeTypeReference complexCodeTypeReference = CreateComplexCodeTypeReference(propertySchema);
					clientProperty = CreateProperty(complexCodeTypeReference, propertyName, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else if (propertySchema is not OpenApiSchemaReference && propertySchema.Properties != null && propertySchema.Properties.Count > 0) // for casual type like Category.sub => CategorySub
				{
					//string casualTypeName = currentTypeName + NameFunc.ToTitleCase(refinedPropertyName);
					//if (FindCodeTypeDeclarationInNamespaces(casualTypeName, ns) != null)
					//{
					//	return;
					//}

					//CodeTypeDeclaration casualTypeDeclaration = AddTypeToClassNamespace(casualTypeName, null);//stay with the namespace of the host class
					//AddProperties(casualTypeDeclaration, propertySchema, casualTypeName, null);

					var casualTypeName = settings.PrefixWithTypeName ? currentTypeName + Renamer.RefinePropertyName(propertyName) : Renamer.RefinePropertyName(propertyName);
					CodeTypeDeclaration found = FindCodeTypeDeclarationInNamespaces(casualTypeName, null); //It could happenen when generating sync and async functions in C#
					if (found == null)
					{
						CodeTypeDeclaration casualTypeDeclaration = AddTypeToClassNamespace(casualTypeName, null);//stay with the namespace of the host class
						AddProperties(casualTypeDeclaration, propertySchema, casualTypeName, null);
					}


					var ctr = TypeRefHelper.TranslateToClientTypeReference(casualTypeName);
					clientProperty = CreateProperty(ctr, propertyName, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else if (primitivePropertyType == "object" && propertySchema.AdditionalProperties != null) // for dictionary
				{
					CodeTypeReference dicKeyTypeRef = TypeRefHelper.TranslateToClientTypeReference(typeof(string));
					CodeTypeReference dicValueTypeRef;
					if (propertySchema.AdditionalProperties.Properties?.Count == 0 //not casual type
						&& propertySchema.AdditionalProperties is not OpenApiSchemaReference // not complex type
						&& propertySchema.AdditionalProperties.Items == null // not casual array type
						&& (propertySchema.AdditionalProperties.Type == null || propertySchema.AdditionalProperties.Type == JsonSchemaType.Object))
					{
						dicValueTypeRef = new CodeTypeReference(typeof(object));
					}
					else
					{
						dicValueTypeRef = PropertySchemaToCodeTypeReference(propertySchema.AdditionalProperties, typeDeclaration.Name, refinedPropertyName);
					}

					CodeTypeReference dicCtr = new(typeof(Dictionary<,>).FullName, dicKeyTypeRef, dicValueTypeRef); //for client codes, Dictionary is better than IDictionary, no worry of different implementation of IDictionary
					clientProperty = CreateProperty(dicCtr, propertyName, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else if (propertySchema.Enum == null || propertySchema.Enum.Count == 0) // for primitive type
				{
					Type simpleType = TypeRefHelper.PrimitiveSwaggerTypeToClrType(primitivePropertyType, propertySchema.Format);
					clientProperty = CreatePropertyOfType(propertyName, simpleType, isRequired);
					SetClientPropertyTypeInfo(clientProperty, false, false, simpleType);
				}
				else if (propertySchema.Enum?.Count > 0 && primitivePropertyType == "string") // for string enum
				{
					string[] enumMemberNames;
					try
					{
						enumMemberNames = GetStringsFromEnumList(propertySchema.Enum);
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
						clientProperty = CreateProperty(enumReference, propertyName, isRequired);
					}
					else
					{
						clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, refId, ns, isRequired);
					}

					SetClientPropertyTypeInfo(clientProperty, false, false);
				}
				else if (primitivePropertyType != "string" && TypeAliasDic.TryGet(primitivePropertyType, out string aliasTypeName)) //check TypeAliasDic
				{
					var r = new CodeTypeReference(aliasTypeName);
					clientProperty = CreateProperty(r, propertyName, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else if (propertySchema is OpenApiSchemaReference)
				{
					CodeTypeReference complexCodeTypeReference = CreateComplexCodeTypeReference(propertySchema);
					clientProperty = CreateProperty(complexCodeTypeReference, propertyName, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
				else // for casual enum
				{
					clientProperty = GenerateCasualEnumForProperty(propertySchema, typeDeclaration.Name, propertyName, refId, ns, isRequired);
					SetClientPropertyTypeInfo(clientProperty, true, false);
				}
			}

			if (isRequired)
			{
				clientProperty.CustomAttributes.Add(new CodeAttributeDeclaration("System.ComponentModel.DataAnnotations.Required"));
			}

			AddValidationAttributes(propertySchema, clientProperty);
			CreateMemberDocComment(refId, propertySchema, clientProperty, schema);
			typeDeclaration.Members.Add(clientProperty);
		}

		string RefineTsEnumMemberName(string s)
		{
			var isValidEnumName = NameFunc.IsKeyNameValidTsPropertyName(s);
			if (isValidEnumName)
			{
				return s;
			}
			else if (!string.IsNullOrEmpty(s) && float.TryParse(s, out _))
			{
				return Renamer.RefineEnumMemberName(s).Replace("'", "\\'");
			}

			return $"'{s.Replace("'", "\\'")}'";
		}

		protected override string[] GetStringsFromEnumList(IList<JsonNode> enumList)
		{
			return enumList.Select(d =>
			{
				if (d is null || d.IsJsonNullSentinel())
				{
					return "null";
				}

				if (d is JsonValue value && value.TryGetValue(out string text))
				{
					return RefineTsEnumMemberName(text);
				}

				throw new CodeGenOperationException("Mixed up enum.");
			}).ToArray();
		}

		static void SetClientPropertyTypeInfo(CodeMemberField p, bool isComplex, bool isArray, Type clrPrimitiveType = null)
		{
			p.Type.UserData.Add(Fonlow.TypeScriptCodeDom.UserDataKeys.FieldTypeInfo,
			new FieldTypeInfo
			{
				IsComplex = isComplex,
				IsArray = isArray,
				ClrType = clrPrimitiveType
			});
		}

		/// <summary>
		/// Create casual enum type, then create property.
		/// </summary>
		/// <param name="propertySchema"></param>
		/// <param name="typeDeclarationName"></param>
		/// <param name="propertyName">It may contain 2 single quotes</param>
		/// <param name="ns"></param>
		/// <param name="isRequired"></param>
		/// <returns></returns>
		CodeMemberField GenerateCasualEnumForProperty(IOpenApiSchema propertySchema, string typeDeclarationName, string propertyName, string keyName, string ns, bool isRequired)
		{
			string casualEnumName = typeDeclarationName + Renamer.RefinePropertyName(keyName); // make Pascal case like OrderStatus
			CodeTypeDeclaration existingType = FindCodeTypeDeclarationInNamespaces(casualEnumName, ns);
			if (existingType == null)
			{
				CodeTypeDeclaration casualEnumTypeDeclaration = PodGenHelper.CreatePodClientEnum(ClientNamespace, casualEnumName);
				AddEnumMembers(casualEnumTypeDeclaration, propertySchema.Enum);
				Trace.TraceInformation($"Casual enum {casualEnumName} added for {typeDeclarationName}/{propertyName}.");
			}

			return CreateProperty(propertyName, casualEnumName, isRequired);

		}

		CodeMemberField CreatePropertyOfType(string propertyName, Type type, bool isRequired)
		{
			string memberName = propertyName + (isRequired ? String.Empty : "?");
			CodeMemberField result = new() { Type = TranslateToClientTypeReference(type), Name = memberName };
			result.Attributes = MemberAttributes.Public | MemberAttributes.Final;
			return result;
		}

		protected override void CreateMemberDocComment(string refId, IOpenApiSchema memberSchema, CodeMemberField propertyField, IOpenApiSchema modelSchema)
		{
			string memberComment = memberSchema.Description;
			if (!String.IsNullOrEmpty(memberComment))
			{
				bool funky = memberComment.Contains("*/");
				if (funky)
				{
					memberComment = memberComment.Replace("*/", "");
					Trace.TraceWarning($"Component {refId} with property {propertyField.Name} has Doc comments containing '*/' which is invalid in JSDoc. Please remove it in the definition.");
				}
			}

			if (settings.DataAnnotationsToComments)
			{
				var ss = ComponentsHelper.GetCommentsFromAnnotations(memberSchema, refId, modelSchema, true);
				if (!String.IsNullOrEmpty(memberComment))
				{
					ss.Insert(0, memberComment);
				}

				if (!ComponentsHelper.FieldSchemaContainsValueConstraints(memberSchema))
				{
					var fieldTypeInfo = propertyField.Type.UserData.Contains(Fonlow.TypeScriptCodeDom.UserDataKeys.FieldTypeInfo) ?
					propertyField.Type.UserData[Fonlow.TypeScriptCodeDom.UserDataKeys.FieldTypeInfo] as FieldTypeInfo
					: null;
					if (fieldTypeInfo != null && fieldTypeInfo.ClrType != null && dotNetTypeCommentDic.TryGetValue(fieldTypeInfo.ClrType, out string ctm))
					{
						ss.Add(ctm);
					}
				}

				if (memberSchema.Type == JsonSchemaType.Array && memberSchema.Items?.OneOf?.Count > 0)
				{
					var typeList = memberSchema.Items.OneOf.Select(d => d.GetRefId()).Where(d=>!string.IsNullOrEmpty(d));
					var typeListText = string.Join(", ", typeList);
					ss.Add("Array member types: " + typeListText);
				}

				if (ss.Count > 0)
				{
					propertyField.Comments.Add(new CodeCommentStatement(Fonlow.DocComment.StringFunctions.IndentedArrayToString(ss), true));
				}
			}
			else
			{
				if (!string.IsNullOrEmpty(memberComment))
				{
					propertyField.Comments.Add(new CodeCommentStatement(memberComment, true));
				}
			}
		}

		/// <summary>
		/// Translate a service type into a CodeTypeReference for client.
		/// </summary>
		/// <param name="type">CLR type of the service</param>
		/// <returns></returns>
		public CodeTypeReference TranslateToClientTypeReference(Type type)
		{
			if (type == null)
			{
				return new CodeTypeReference("void");
			}

			if (TypeHelper.IsDotNetSimpleType(type))
			{
				string typeText = Fonlow.TypeScriptCodeDom.TypeMapper.MapToTsBasicType(type);
				return new CodeTypeReference(typeText);
			}
			else if (type.IsArray)
			{
				Debug.Assert(type.Name.EndsWith(']'));
				Type elementType = type.GetElementType();
				int arrayRank = type.GetArrayRank();
				return CreateArrayTypeReference(elementType, arrayRank);
			}

			string tsBasicTypeText = Fonlow.TypeScriptCodeDom.TypeMapper.MapToTsBasicType(type);
			if (tsBasicTypeText != null)
			{
				return new CodeTypeReference(tsBasicTypeText);
			}

			CodeTypeReference actionResultTypeReference = TranslateActionResultToClientTypeReference(type);
			if (actionResultTypeReference != null)
			{
				return actionResultTypeReference;
			}

			return new CodeTypeReference("any");
		}

		public CodeTypeReference CreateArrayTypeReference(Type elementType, int arrayRank)
		{
			CodeTypeReference otherArrayType = new(new CodeTypeReference(), arrayRank)//CodeDom does not care. The baseType is always overwritten by ArrayElementType.
			{
				ArrayElementType = TranslateToClientTypeReference(elementType),
			};
			return otherArrayType;
		}

		static CodeMemberField CreateProperty(string propertyName, string typeName, bool isRequired)
		{
			string memberName = propertyName + (isRequired ? String.Empty : "?");
			CodeMemberField result = new() { Type = ComponentsHelper.TranslateTypeNameToClientTypeReference(typeName), Name = memberName };
			result.Attributes = MemberAttributes.Public | MemberAttributes.Final;
			return result;
		}

		static CodeMemberField CreateProperty(CodeTypeReference codeTypeReference, string propertyName, bool isRequired)
		{
			string memberName = propertyName + (isRequired ? String.Empty : "?");
			CodeMemberField result = new(codeTypeReference, memberName)
			{
				Attributes = MemberAttributes.Public | MemberAttributes.Final
			};

			return result;
		}

		static CodeTypeReference TranslateActionResultToClientTypeReference(Type type)
		{
			if (type.FullName.Contains("System.Net.Http.HttpResponseMessage") || type.FullName.Contains("System.Web.Http.IHttpActionResult") || type.FullName.Contains("Microsoft.AspNetCore.Mvc.IActionResult") || type.FullName.Contains("Microsoft.AspNetCore.Mvc.ActionResult"))
			{
				return new CodeTypeReference("response");
			}

			return null;
		}

		protected override void CreateTypeDocComment(string refId, IOpenApiSchema typeSchema, CodeTypeMember typeDeclaration)
		{
			string typeComment = typeSchema.Description;
			if (String.IsNullOrEmpty(typeComment))
			{
				return;
			}

			bool funky = typeComment.Contains("*/");
			if (funky)
			{
				typeComment = typeComment.Replace("*/", "");
				Trace.TraceWarning($"Component {refId} has Doc comments containing '*/' which is invalid in JSDoc. Please remove it in the definition.");
			}

			typeDeclaration.Comments.Add(new CodeCommentStatement(typeComment, true));
		}

		public override void AddEnumMembers(CodeTypeDeclaration typeDeclaration, IList<JsonNode> enumTypeList)
		{
			int k = 0;
			foreach (JsonNode enumMember in enumTypeList)
			{
				string memberName;
				object initValue = k;

				if (enumMember is null || enumMember.IsJsonNullSentinel())
				{
					memberName = "_null";
				}
				else if (enumMember.GetValueKind() == JsonValueKind.String)
				{
					string text = enumMember.GetValue<string>();
					memberName = RefineTsEnumMemberName(text);
					if (settings.EnumToString)
					{
						initValue = "'" + text.Replace("'", "\\'") + "'";
					}
				}
				else if (enumMember.GetValueKind() == JsonValueKind.Number)
				{
					string raw = enumMember.ToJsonString();
					if (long.TryParse(raw, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out long longValue))
					{
						memberName = Renamer.RefineEnumMemberName(longValue.ToString());
					}
					else
					{
						double doubleValue = double.Parse(raw, CultureInfo.InvariantCulture);
						memberName = Renamer.RefineEnumMemberName(doubleValue.ToString());
						initValue = double.IsInteger(doubleValue) ? Convert.ToInt32(doubleValue) : doubleValue;
					}
				}
				else
				{
					throw new ArgumentException($"Not yet supported enumMember of {enumMember.GetValueKind()} with {typeDeclaration.Name}");
				}

				typeDeclaration.Members.Add(new CodeMemberField
				{
					Name = memberName,
					InitExpression = new CodePrimitiveExpression(initValue),
				});
				k++;
			}
		}

		/// <summary>
		/// Add type as interface for TS.
		/// </summary>
		/// <param name="typeName"></param>
		/// <param name="ns"></param>
		/// <returns></returns>
		public override CodeTypeDeclaration AddTypeToClassNamespace(string typeName, string ns)
		{
			if (String.IsNullOrEmpty(ns))
			{
				return PodGenHelper.CreatePodClientInterface(ClientNamespace, typeName); // type as interface
			}
			else
			{
				var foundNamespace = ClassNamespaces.Find(d => d.Name == ns);
				if (foundNamespace == null)
				{
					foundNamespace = AddNamespaceDeclarationIfNotExist(ns);
				}

				return PodGenHelper.CreatePodClientInterface(foundNamespace, typeName); //type as interface
			}
		}

		protected override void AddValidationAttributes(IOpenApiSchema fieldSchema, CodeMemberField memberField)
		{
			base.AddValidationAttributes(fieldSchema, memberField);

			if (!string.IsNullOrEmpty(fieldSchema.Pattern))
			{
				var escapedPattern = fieldSchema.Pattern
					.Replace("\\'", "\\\\'") // must run first before escaping single quote
					.Replace("'", "\\'")
					.Replace("\\0", "0o")
					;

				var escapedPattern2 = RegexFunctions.EscapeRegexCapturingGroup(escapedPattern);
				/* sometimes the regex contains symbols of single quote. And https://developer.mozilla.org/en-US/docs/Web/JavaScript/Reference/Errors/Deprecated_octal
				openapi-directory\APIs\amazonaws.com\AWSMigrationHub\2017-05-31 has the deprecated expression of octal

				OpenApi yaml uses double quote to escape quote, while json prefers backslash quote.
				for example: openapi-directory\APIs\amazonaws.com\cur\2017-01-06
				*/
				CodeSnippetExpression patternTextExpression = new(escapedPattern2);
				CodeAttributeDeclaration pa = new("System.ComponentModel.DataAnnotations.RegularExpressionAttribute", new CodeAttributeArgument(patternTextExpression));
				memberField.CustomAttributes.Add(pa);
			}
		}

		protected override string CreateTypeTextForArrayContainingMultipleTypes(IList<IOpenApiSchema> list)
		{
			return "System.Object"; // many Swagger/OpenAPI definitions define base type and so called sub-types not friendly to Object Oriented programming. Like what in Open AI OpenApi def.
		}
	}

}
