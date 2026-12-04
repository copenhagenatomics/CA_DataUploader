using CA_DataUploaderLib.IOconf;
using Microsoft.VisualStudio.TestTools.UnitTesting;
using System;

namespace UnitTests
{
    [TestClass]
    public class IOconfLoopServerTests
    {
        private const string Account = "Account; John Doe; john@example.com; mypassword";

        [TestMethod]
        public void LoopServerOverrulesServerInLoopName()
        {
            var ioconf = new IOconfFile([
                "LoopName; TestLoop; Normal; https://stagingtsserver.copenhagenatomics.com",
                "LoopServer; https://otherserver.example.com",
                Account]);

            Assert.AreEqual("https://otherserver.example.com", ioconf.GetLoopServer());
            var connectionInfo = ioconf.GetConnectionInfo();
            Assert.AreEqual("https://otherserver.example.com", connectionInfo.Server);
            Assert.AreEqual("TestLoop", connectionInfo.LoopName);
        }

        [TestMethod]
        public void LoopServerOverrulesDefaultServerWhenLoopNameHasNoServer()
        {
            var ioconf = new IOconfFile([
                "LoopName; TestLoop; Normal",
                "LoopServer; http://localhost:8080",
                Account]);

            Assert.AreEqual("http://localhost:8080", ioconf.GetLoopServer());
            Assert.AreEqual("http://localhost:8080", ioconf.GetConnectionInfo().Server);
        }

        [TestMethod]
        public void LoopServerOverrulesDefaultServerWithoutLoopName()
        {
            var ioconf = new IOconfFile(["LoopServer; https://otherserver.example.com"]);

            Assert.AreEqual("https://otherserver.example.com", ioconf.GetLoopServer());
        }

        [TestMethod]
        public void LoopServerCanBeBeforeLoopName()
        {
            var ioconf = new IOconfFile([
                "LoopServer; https://otherserver.example.com",
                "LoopName; TestLoop; Normal; https://stagingtsserver.copenhagenatomics.com",
                Account]);

            Assert.AreEqual("https://otherserver.example.com", ioconf.GetConnectionInfo().Server);
        }

        [TestMethod]
        public void WithoutLoopServerTheServerInLoopNameIsUsed()
        {
            var ioconf = new IOconfFile([
                "LoopName; TestLoop; Normal; https://loopnameserver.example.com",
                Account]);

            Assert.AreEqual("https://loopnameserver.example.com", ioconf.GetLoopServer());
            Assert.AreEqual("https://loopnameserver.example.com", ioconf.GetConnectionInfo().Server);
        }

        [TestMethod]
        public void WithoutLoopServerOrServerInLoopNameTheDefaultServerIsUsed()
        {
            var ioconf = new IOconfFile([
                "LoopName; TestLoop; Normal",
                Account]);

            Assert.AreEqual("https://stagingtsserver.copenhagenatomics.com", ioconf.GetLoopServer());
        }

        [DataRow("not-a-url")]
        [DataRow("example.com")]
        [DataRow("ftp://example.com")]
        [DataRow("https://")]
        [DataRow("https://exa mple.com")]
        [DataRow("https://example.com:65536")]
        [TestMethod]
        public void InvalidServer(string server)
        {
            var ex = Assert.Throws<FormatException>(() => new IOconfLoopServer($"LoopServer; {server}", 0));
            Assert.StartsWith("Invalid server URL:", ex.Message, ex.Message);
        }

        [DataRow("LoopServer")]
        [DataRow("LoopServer;")]
        [DataRow("LoopServer; https://otherserver.example.com; https://thirdserver.example.com")]
        [TestMethod]
        public void WrongFormat(string row)
        {
            Assert.Throws<FormatException>(() => new IOconfLoopServer(row, 0));
        }

        [TestMethod]
        public void MultipleLoopServerLinesAreRejected()
        {
            var ex = Assert.Throws<FormatException>(() => new IOconfFile([
                "LoopName; TestLoop; Normal",
                "LoopServer; https://otherserver.example.com",
                "LoopServer; https://thirdserver.example.com",
                Account]));
            Assert.StartsWith("Duplicate configuration key", ex.Message, ex.Message);
        }
    }
}
