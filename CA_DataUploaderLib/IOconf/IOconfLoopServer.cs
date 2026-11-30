using System;

namespace CA_DataUploaderLib.IOconf
{
    /// <summary>
    /// Overrules the server specified in the LoopName-line (or the default server when the LoopName-line does not specify one).
    /// </summary>
    public class IOconfLoopServer : IOconfState
    {
        public const string TypeName = "LoopServer";

        public IOconfLoopServer(string row, int lineNum) : base(row, lineNum, TypeName)
        {
            Format = $"{TypeName};Server";

            var list = ToList();
            if (list.Count != 2)
                throw new FormatException($"{TypeName}: wrong format: {row}{Environment.NewLine}{Format}");
            Server = list[1];
            IOconfLoopName.ValidateServer(Server);
        }

        public readonly string Server;

        public override string UniqueKey() => Type;
        protected override void ValidateName(string name) { } // the server URL is in the name position, it is validated in the constructor instead
    }
}
