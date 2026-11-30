// © 2026, Worth Systems.

using Common.Models.Messages.Base;
using Common.Models.Responses;
using System.Net;

namespace Common.Models.Messages.Successes
{
    /// <summary>
    /// Processing of notification was successful and handed something on, e.g. a notification to "Notify NL".
    /// </summary>
    /// <remarks>
    ///   <see cref="HttpStatusCode.Created"/>, like a klantcontact created from a delivery receipt; a notification that
    ///   was processed without sending anything new is <see cref="ProcessingSucceeded"/> (<see cref="HttpStatusCode.Accepted"/>).
    /// </remarks>
    /// <seealso cref="BaseSimpleStandardResponseBody"/>
    public sealed record ProcessingSent : BaseSimpleStandardResponseBody
    {
        /// <summary>
        /// Initializes a new instance of the <see cref="ProcessingSent"/> class.
        /// </summary>
        /// <param name="result">The processing result.</param>
        public ProcessingSent(ProcessingResult result)
            : base(HttpStatusCode.Created, result)
        {
        }
    }
}
