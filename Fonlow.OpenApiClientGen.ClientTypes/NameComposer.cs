using Microsoft.OpenApi;
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.CodeDom;
using System.Text.RegularExpressions;

namespace Fonlow.OpenApiClientGen.ClientTypes
{
	/// <summary>
	/// Helper functions to compose names from Open API meta data
	/// </summary>
	public class NameComposer
	{
		public NameComposer(ISettings settings, IRenamer renamer)
		{
			this.settings = settings;
			this.renamer = renamer;
			if (settings.ActionNameStrategy == ActionNameStrategy.NormalizedOperationId)
			{
				if (String.IsNullOrEmpty(settings.RegexForNormalizedOperationId))
				{
					throw new ArgumentException("When having ActionNameStrategy.NormalizedOperationId you should define RegexForNormalizedOperationId", nameof(settings));
				}

				regex = new Regex(settings.RegexForNormalizedOperationId);
			}
		}

		readonly ISettings settings;
		readonly IRenamer renamer;

		/// <summary>
		/// Construct action name according to OpenApiOperaton, httpMethod and ActionNameStrategy.
		/// </summary>
		/// <param name="op"></param>
		/// <param name="httpMethod"></param>
		/// <returns></returns>
		public string GetActionName(OpenApiOperation op, string httpMethod, string path)
		{
			string actionName;
			switch (settings.ActionNameStrategy)
			{
				case ActionNameStrategy.Default: actionName = String.IsNullOrEmpty(op.OperationId) ? ComposeActionName(op, httpMethod) : ToTitleCase(op.OperationId); break;
				case ActionNameStrategy.OperationId: actionName = ToTitleCase(op.OperationId); break;
				case ActionNameStrategy.MethodQueryParameters: actionName = ComposeActionNameForPathAsContainer(op, httpMethod); break;
				case ActionNameStrategy.PathMethodQueryParameters: actionName = ComposeActionNameWithPath(op, httpMethod, path); break;
				case ActionNameStrategy.NormalizedOperationId:
					try
					{
						actionName = NormalizeOperationId(op.OperationId);
					}
					catch (ArgumentNullException)
					{
						throw new CodeGenOperationException($"Definition {path}=>{httpMethod} does not contain OperationId");
					}

					break;
				default: throw new InvalidDataException("Impossible");
			}
			;

			return renamer.RefinePropertyName(actionName);
		}

		public string NormalizeOperationId(string s)
		{
			if (String.IsNullOrEmpty(s))
			{
				throw new ArgumentNullException(nameof(s));
			}

			MatchCollection matches = regex.Matches(s);
			string r = String.Join(String.Empty, matches.Select(m => ToTitleCase(m.Value)));
			return r;
		}

		readonly Regex regex;

		/// <summary>
		/// Compose action name according to tags, httpMethod and Parameters.
		/// </summary>
		/// <param name="op"></param>
		/// <param name="httpMethod"></param>
		/// <returns></returns>
		public string ComposeActionName(OpenApiOperation op, string httpMethod)
		{
			if (op.Tags == null || op.Tags.Count == 0)
			{
				throw new ArgumentException("OpenApiOperation does not contain tags for composing action name.");
			}

			string byWhat = op.Parameters == null ? null : String.Join("And", op.Parameters.Where(p => p.In == ParameterLocation.Path || p.In == ParameterLocation.Query).Select(p => NameFunc.ToTitleCase(renamer.RefineParameterName(p.Name))));
			return ToTitleCase(op.Tags.First().Name) + httpMethod + (String.IsNullOrEmpty(byWhat) ? String.Empty : "By" + byWhat);
		}

		/// <summary>
		/// Generate action name with httpMethod and parameters, for actions under a container class named after a path.
		/// </summary>
		/// <param name="op"></param>
		/// <param name="httpMethod"></param>
		/// <returns></returns>
		string ComposeActionNameForPathAsContainer(OpenApiOperation op, string httpMethod)
		{
			string byWhat = op.Parameters == null ? null : String.Join("And", op.Parameters.Where(p => p.In == ParameterLocation.Path || p.In == ParameterLocation.Query).Select(p => NameFunc.ToTitleCase(renamer.RefineParameterName(p.Name))));
			return httpMethod + (String.IsNullOrEmpty(byWhat) ? String.Empty : "By" + byWhat);
		}

		/// <summary>
		/// Generate action name hopefully unique across all paths and operations, under a god container class. Consisting of path, httpMethod and parameters.
		/// </summary>
		/// <param name="op"></param>
		/// <param name="httpMethod"></param>
		/// <param name="path"></param>
		/// <returns></returns>
		string ComposeActionNameWithPath(OpenApiOperation op, string httpMethod, string path)
		{
			string byWhat = op.Parameters == null ? null : String.Join("And", op.Parameters.Where(p => p.In == ParameterLocation.Query).Select(p => NameFunc.ToTitleCase(renamer.RefineParameterName(p.Name))));
			return PathToActionOrContainerName(path) + httpMethod + (String.IsNullOrEmpty(byWhat) ? String.Empty : "By" + byWhat);
		}

		/// <summary>
		/// Container class name for containing client functions, according OpenApiOperation and operation path.
		/// </summary>
		/// <param name="op"></param>
		/// <param name="path"></param>
		/// <returns></returns>
		public string GetContainerName(OpenApiOperation op, string path)
		{
			switch (settings.ContainerNameStrategy)
			{
				case ContainerNameStrategy.Path:
					return PathToActionOrContainerName(path) + settings.ContainerNameSuffix;
				case ContainerNameStrategy.Tags:
					if (op.Tags != null && op.Tags.Count > 0)
					{
						return ToTitleCase(op.Tags.First().Name) + settings.ContainerNameSuffix;//todo: concanate multiple ones?
					}
					else
					{
						return settings.ContainerClassName;
					}
				default:
					return settings.ContainerClassName;
			}
		}

		static string ToTitleCase(string s)
		{
			return String.IsNullOrEmpty(s) ? s : (char.ToUpper(s[0]) + (s.Length > 1 ? s.Substring(1) : String.Empty));
		}

		/// <summary>
		/// Construct the base action name or container name
		/// </summary>
		/// <param name="path"></param>
		/// <returns></returns>
		public string PathToActionOrContainerName(string path)
		{
			Uri uri = new("http://dummy.net" + path.Replace('-', '_'));
			IEnumerable<string> pathSegments = uri.Segments.Select(s =>
			{
				if (s.Contains("%7B") && s.Contains("%7D"))
				{
					return s.Replace("%7B", "_").Replace("%7D", "").Replace('.', '_');
				}

				return s;
			});
			string localPath = String.Join(String.Empty, pathSegments);

			if (!String.IsNullOrEmpty(settings.PathPrefixToRemove) && localPath.StartsWith(settings.PathPrefixToRemove, StringComparison.Ordinal))
			{
				localPath = localPath.Remove(0, settings.PathPrefixToRemove.Length);
			}

			if (!localPath.StartsWith('/'))
			{
				localPath = "/" + localPath;
			}

			Uri uriWithPaths = new("http://dummy.net" + localPath);
			return String.Join(String.Empty, uriWithPaths.Segments.Select(p => ToTitleCase(p.Replace("/", String.Empty))));
		}

		public static string GetOperationReturnComment(OpenApiOperation op)
		{
			if (op.Responses.TryGetValue("200", out IOpenApiResponse goodResponse))
			{
				return goodResponse.Description;
			}

			if (op.Responses.TryGetValue("201", out IOpenApiResponse goodResponse201))
			{
				return goodResponse201.Description;
			}

			if (op.Responses.TryGetValue("default", out IOpenApiResponse goodResponseDefault))
			{
				return goodResponseDefault.Description;
			}

			return null;
		}

	}

}
