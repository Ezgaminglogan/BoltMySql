using System;

namespace BoltMySql
{
    public sealed class BoltOptions
    {
        /// <summary>
        /// Command timeout in seconds. Defaults to 30.
        /// </summary>
        public int CommandTimeoutSeconds { get; set; } = 30;

        /// <summary>
        /// When greater than 0 and <see cref="Logger"/> is set, logs commands whose execution
        /// meets or exceeds this threshold in milliseconds.
        /// </summary>
        public int SlowQueryThresholdMs { get; set; }

        /// <summary>
        /// Optional log sink for SQL execution / slow-query diagnostics (SQL text and timing only; never parameter values).
        /// </summary>
        public Action<string>? Logger { get; set; }

        /// <summary>
        /// Maximum number of rows per multi-row INSERT batch in InsertManyAsync. Defaults to 200.
        /// </summary>
        public int InsertBatchSize { get; set; } = 200;
    }
}
