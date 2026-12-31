using Microsoft.OpenApi;
using Microsoft.OpenApi.Reader;
using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Threading;
using System.Threading.Tasks;
using System.Linq;

namespace Fonlow.OpenApiClientGen;

public static class OpenApiLoader //Claude generated
{
	public static async Task<OpenApiDocument> LoadAsync(
		string pathOrUrl, CancellationToken ct = default)
	{
		var settings = new OpenApiReaderSettings();
		settings.AddYamlReader(); // JSON is built in

#pragma warning disable CA2007 // Consider calling ConfigureAwait on the awaited task
		var (document, diagnostic) =
			await OpenApiDocument.LoadAsync(pathOrUrl, settings, ct);
#pragma warning restore CA2007 // Consider calling ConfigureAwait on the awaited task

		if (document is null)// || diagnostic?.Errors.Count > 0) ignore error for the time being. May show to the users later.
		{
			var errors = string.Join(Environment.NewLine,
				diagnostic?.Errors.Select(e => $"{e.Pointer}: {e.Message}") ?? []);
			throw new InvalidDataException($"Cannot load {pathOrUrl}:\n{errors}");
		}

		return document;
	}
}
