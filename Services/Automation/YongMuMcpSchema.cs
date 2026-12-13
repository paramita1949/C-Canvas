using System.Collections.Generic;

namespace ImageColorChanger.Services.Automation
{
    public static class YongMuMcpSchema
    {
        public static CanvasMcpToolDefinition Tool(
            string name,
            string description,
            IDictionary<string, object> properties = null,
            IReadOnlyList<string> required = null)
        {
            return new CanvasMcpToolDefinition
            {
                Name = name,
                Description = description,
                InputSchema = new Dictionary<string, object>
                {
                    ["type"] = "object",
                    ["properties"] = properties ?? new Dictionary<string, object>(),
                    ["required"] = required ?? new string[0]
                }
            };
        }

        public static Dictionary<string, object> NumberProperty(string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "number",
                ["description"] = description
            };
        }

        public static Dictionary<string, object> StringProperty(string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "string",
                ["description"] = description
            };
        }

        public static Dictionary<string, object> BooleanProperty(string description)
        {
            return new Dictionary<string, object>
            {
                ["type"] = "boolean",
                ["description"] = description
            };
        }
    }
}
