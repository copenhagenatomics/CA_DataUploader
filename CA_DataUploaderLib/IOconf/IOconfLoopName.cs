using System;
using System.Text.RegularExpressions;

namespace CA_DataUploaderLib.IOconf
{
    public class IOconfLoopName : IOconfState
    {
        public IOconfLoopName(string row, int lineNum) : base(row, lineNum, "LoopName")
        {
            Format = "LoopName;Name;DebugLevel;[Server]";

            var list = ToList();
            if (!Enum.TryParse<CALogLevel>(list[2], out LogLevel)) throw new FormatException("IOconfLoopName: wrong LogLevel: " + row);
            Server = list.Count > 3 ? list[3] : "https://stagingtsserver.copenhagenatomics.com";
            ValidateServer(Server);
        }

        internal static void ValidateServer(string server)
        {
            if (!Uri.TryCreate(server, UriKind.Absolute, out var serverUri) ||
                (serverUri.Scheme != Uri.UriSchemeHttp && serverUri.Scheme != Uri.UriSchemeHttps) ||
                !serverUri.IsWellFormedOriginalString())
            {
                throw new FormatException($"Invalid server URL: {server}. Expected an absolute HTTP or HTTPS URL.");
            }
        }

        public static IOconfLoopName Default { get; } = 
            new IOconfLoopName($"LoopName;{ Environment.MachineName };Normal;https://stagingtsserver.copenhagenatomics.com", 0);

        public readonly CALogLevel LogLevel;
        public readonly string Server;

        protected override void ValidateName(string name)
        {
            if (!new Regex(@"^[a-zA-Z_-]+[a-zA-Z0-9_-]*$").IsMatch(name))
                throw new FormatException($"Invalid loop name: {name}. Name can only contain letters, numbers (except as the first character), hyphen and underscore.");
        }
    }
}
