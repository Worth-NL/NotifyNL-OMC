// © 2026, Worth Systems.

using Common.Constants;
using NUnit.Framework;
using System.Reflection;
using System.Text.RegularExpressions;

namespace Common.Tests.Unit.Constants
{
    /// <summary>
    /// Every text OMC writes into a klantcontact is read by an employee or the citizen, who do not know OMC or Notify NL,
    /// so none of them names either (#281).
    /// </summary>
    [TestFixture]
    public sealed class UxMessagesTests
    {
        private static readonly Regex s_systemName = new(@"Notify|\bOMC\b", RegexOptions.IgnoreCase);

        private static IEnumerable<TestCaseData> AllTexts()
        {
            IEnumerable<Type> classes = typeof(UxMessages).GetNestedTypes(BindingFlags.Public).Prepend(typeof(UxMessages));

            foreach (Type type in classes)
            {
                foreach (FieldInfo field in type.GetFields(BindingFlags.Public | BindingFlags.Static)
                             .Where(field => field.IsLiteral && field.FieldType == typeof(string)))
                {
                    yield return new TestCaseData((string)field.GetRawConstantValue()!)
                        .SetName($"{nameof(Text_NamesNoSystem)}({type.Name}.{field.Name})");
                }
            }
        }

        [Test]
        public void AllTexts_AreFound()
        {
            Assert.That(AllTexts().Count(), Is.GreaterThan(30));
        }

        [TestCaseSource(nameof(AllTexts))]
        public void Text_NamesNoSystem(string text)
        {
            Assert.That(s_systemName.IsMatch(text), Is.False, text);
        }

        private static IEnumerable<TestCaseData> AllReasons()
        {
            return typeof(UxMessages.Reasons).GetFields(BindingFlags.Public | BindingFlags.Static)
                .Where(field => field.IsLiteral && field.FieldType == typeof(string))
                .Select(field => new TestCaseData((string)field.GetRawConstantValue()!)
                    .SetName($"{nameof(Reason_IsWrittenLikeTheOthers)}({field.Name})"));
        }

        [TestCaseSource(nameof(AllReasons))]
        public void Reason_IsWrittenLikeTheOthers(string reason)
        {
            // Every reason follows "Reden: " the same way: lower case, without a full stop
            Assert.Multiple(() =>
            {
                Assert.That(char.IsLower(reason[0]), Is.True, reason);
                Assert.That(reason, Does.Not.EndWith("."), reason);
            });
        }
    }
}
