namespace Mistral.SDK
{
    /// <summary>
    /// The levels that Mistral knows for <c>reasoning_effort</c>. Not every model accepts every level,
    /// see https://docs.mistral.ai/capabilities/reasoning
    /// </summary>
    public static class ReasoningEffortLevels
    {
        /// <summary>No reasoning.</summary>
        public const string None = "none";

        /// <summary>The least reasoning.</summary>
        public const string Minimal = "minimal";

        /// <summary>Low reasoning.</summary>
        public const string Low = "low";

        /// <summary>Medium reasoning.</summary>
        public const string Medium = "medium";

        /// <summary>High reasoning.</summary>
        public const string High = "high";

        /// <summary>Extra high reasoning.</summary>
        public const string XHigh = "xhigh";

        /// <summary>The most reasoning.</summary>
        public const string Max = "max";
    }
}
