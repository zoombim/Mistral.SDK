using Mistral.SDK.Converters;
using System;
using System.Collections.Generic;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Mistral.SDK.DTOs
{
	public class ResponseFormat
	{
		[JsonConverter(typeof(JsonPropertyNameEnumConverter<ResponseFormatEnum>))]
		public enum ResponseFormatEnum
		{
			/// <summary>
			/// Enum json for value: json_object
			/// </summary>
			[JsonPropertyName("json_object")]
			JSON = 1,

			/// <summary>
			/// Enum json schema for value: json_schema
			/// </summary>
			[JsonPropertyName("json_schema")]
			JSON_SCHEMA = 2
		}

		/// <summary>
		/// The output type
		/// </summary>
		[JsonPropertyName("type")]
		
		public ResponseFormatEnum Type { get; set; }

		/// <summary>
		/// The schema that the output must follow. Only used when <see cref="Type"/> is <see cref="ResponseFormatEnum.JSON_SCHEMA"/>.
		/// </summary>
		[JsonPropertyName("json_schema")]
		public ResponseFormatJsonSchema JsonSchema { get; set; }
	}

	/// <summary>
	/// The JSON schema of a <see cref="ResponseFormat"/>.
	/// </summary>
	public class ResponseFormatJsonSchema
	{
		/// <summary>
		/// The name of the schema. Required by the API.
		/// </summary>
		[JsonPropertyName("name")]
		public string Name { get; set; }

		/// <summary>
		/// Describes to the model what the output is for.
		/// </summary>
		[JsonPropertyName("description")]
		public string Description { get; set; }

		/// <summary>
		/// The JSON schema. Required by the API.
		/// </summary>
		[JsonPropertyName("schema")]
		public JsonElement Schema { get; set; }

		/// <summary>
		/// Whether the output must follow the schema exactly.
		/// </summary>
		[JsonPropertyName("strict")]
		public bool Strict { get; set; }
	}
}
