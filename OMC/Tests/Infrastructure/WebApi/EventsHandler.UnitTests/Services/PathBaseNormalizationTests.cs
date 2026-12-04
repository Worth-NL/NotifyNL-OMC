// © 2026, Worth Systems.

namespace EventsHandler.Tests.Unit.Services
{
    /// <summary>
    /// <c>OMC_CONTEXT_PATH</c>, normalised once at startup: a request outside it is redirected into it, so it must always
    /// make a path on this host (#286).
    /// </summary>
    [TestFixture]
    public sealed class PathBaseNormalizationTests
    {
        [TestCase(null)]
        [TestCase("")]
        [TestCase("   ")]
        [TestCase("/")]
        [TestCase("///")]
        public void NormalizePathBase_EmptyOrOnlySlashes_IsNoPathBase(string? configured)
        {
            Assert.That(Program.NormalizePathBase(configured), Is.Empty);
        }

        [TestCase("/omc", "/omc")]
        [TestCase("/omc/", "/omc")]
        [TestCase(" /omc// ", "/omc")]
        [TestCase("/notify/omc", "/notify/omc")]
        public void NormalizePathBase_Path_LosesTheSlashAtTheEnd(string configured, string expected)
        {
            Assert.That(Program.NormalizePathBase(configured), Is.EqualTo(expected));
        }

        [TestCase("omc")]
        [TestCase("//omc")]
        [TestCase("/omc//api")]
        [TestCase("/\\omc")]
        [TestCase("https://example.com/omc")]
        public void NormalizePathBase_NotASinglePath_RefusesToStart(string configured)
        {
            Assert.Throws<InvalidOperationException>(() => Program.NormalizePathBase(configured));
        }
    }
}
