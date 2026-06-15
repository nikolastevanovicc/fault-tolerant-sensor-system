using System;
using System.Collections.Generic;
using System.Text;

namespace Shared.Dtos
{
    public sealed record SecureSensorReadingRequestDto
    {
        public required string SensorId { get; init; }

        public required string EncryptedPayload { get; init; }

        public required string Iv { get; init; }

        public required string Signature { get; init; }
    }
}
