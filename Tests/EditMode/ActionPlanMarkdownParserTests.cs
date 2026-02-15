using CodecksBacklog.Core;
using NUnit.Framework;

namespace CodecksBacklog.Tests
{
    public sealed class ActionPlanMarkdownParserTests
    {
        [Test]
        public void Parse_WhenDocumentContainsPhases_ExtractsPhaseItems()
        {
            var markdown = @"
## Phase 1 - Foundation
[done] Done
Some details.

## Phase 2 - Integration
[in-progress] In progress
More details.";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(2));
            Assert.That(items[0].title, Is.EqualTo("Foundation"));
            Assert.That(items[0].initialStatus, Is.EqualTo(BacklogStatus.Done));
            Assert.That(items[1].initialStatus, Is.EqualTo(BacklogStatus.InProgress));
            Assert.That(items[0].externalKey, Does.StartWith("actionplan:phase-1-"));
        }

        [Test]
        public void Parse_WhenDocumentContainsCheckboxes_ExtractsCheckboxItems()
        {
            var markdown = @"
## Workstream
- [ ] First task
- [x] Second task
";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(2));
            Assert.That(items[0].title, Is.EqualTo("First task"));
            Assert.That(items[0].initialStatus, Is.EqualTo(BacklogStatus.NotStarted));
            Assert.That(items[1].initialStatus, Is.EqualTo(BacklogStatus.Done));
            Assert.That(items[0].externalKey, Does.StartWith("actionplan:workstream-"));
        }

        [Test]
        public void Parse_WhenDocumentContainsNestedCheckboxes_AssignsParentAndSortOrder()
        {
            var markdown = @"
## Backlog
- [ ] Parent <!-- backlog-key:k:parent -->
  Parent body line
  - [ ] Child one <!-- backlog-key:k:child1 -->
    Child body
  - [x] Child two <!-- backlog-key:k:child2 -->
- [ ] Other <!-- backlog-key:k:other -->
";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(4));
            Assert.That(items[0].externalKey, Is.EqualTo("k:parent"));
            Assert.That(items[0].parentExternalKey, Is.EqualTo(string.Empty));
            Assert.That(items[0].body, Is.EqualTo("Parent body line"));
            Assert.That(items[0].sortIndex, Is.EqualTo(1));

            Assert.That(items[1].externalKey, Is.EqualTo("k:child1"));
            Assert.That(items[1].parentExternalKey, Is.EqualTo("k:parent"));
            Assert.That(items[1].body, Is.EqualTo("  Child body"));
            Assert.That(items[1].sortIndex, Is.EqualTo(2));

            Assert.That(items[2].externalKey, Is.EqualTo("k:child2"));
            Assert.That(items[2].parentExternalKey, Is.EqualTo("k:parent"));
            Assert.That(items[2].initialStatus, Is.EqualTo(BacklogStatus.Done));
            Assert.That(items[2].sortIndex, Is.EqualTo(3));

            Assert.That(items[3].externalKey, Is.EqualTo("k:other"));
            Assert.That(items[3].parentExternalKey, Is.EqualTo(string.Empty));
            Assert.That(items[3].sortIndex, Is.EqualTo(4));
        }

        [Test]
        public void Parse_WhenBodyContainsIndentedHeadingsAndNestedLists_PreservesBodyMarkdown()
        {
            var markdown = @"
## Backlog
- [ ] Task <!-- backlog-key:k:1 -->
  Intro line.

  ### Details
  - bullet a
    - bullet b
";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(1));
            Assert.That(items[0].externalKey, Is.EqualTo("k:1"));
            Assert.That(items[0].body, Is.EqualTo("Intro line.\n\n### Details\n- bullet a\n  - bullet b"));
        }

        [Test]
        public void Parse_WhenCheckboxHasExplicitStatusMarker_UsesIt()
        {
            var markdown = @"
## Backlog
- [ ] Task <!-- backlog-key:k:1 --> <!-- backlog-status:InProgress -->
- [x] Done task <!-- backlog-key:k:2 --> <!-- backlog-status:NotStarted -->
";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(2));
            Assert.That(items[0].externalKey, Is.EqualTo("k:1"));
            Assert.That(items[0].initialStatus, Is.EqualTo(BacklogStatus.InProgress));
            Assert.That(items[1].externalKey, Is.EqualTo("k:2"));
            Assert.That(items[1].initialStatus, Is.EqualTo(BacklogStatus.Done));
        }

        [Test]
        public void Parse_WhenVisualStatusMarkersArePresent_NormalizesToText()
        {
            var markdown = @"
## Phase 10 - Weapon improvements
[🟡] In progress
- [✅] Projectile modules complete
- [⬜] Beam polish remaining
";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(1));
            Assert.That(items[0].initialStatus, Is.EqualTo(BacklogStatus.InProgress));
            Assert.That(items[0].body, Does.Contain("In progress"));
            Assert.That(items[0].body, Does.Contain("- Done Projectile modules complete"));
            Assert.That(items[0].body, Does.Contain("- Not started Beam polish remaining"));
            Assert.That(items[0].body, Does.Not.Contain("[✅]"));
            Assert.That(items[0].body, Does.Not.Contain("[⬜]"));
            Assert.That(items[0].body, Does.Not.Contain("[🟡]"));
        }
        [Test]
        public void Parse_WhenCheckboxContainsAccentedText_PreservesTitleAndBody()
        {
            var markdown =
                "\n## In Progress\n" +
                "- [ ] Am\u00E9lioration FireBall <!-- backlog-key:k:accent -->\n" +
                "  Port\u00E9e \u00E0 ajuster pour le h\u00E9ros.\n";

            var parser = new ActionPlanMarkdownParser();
            var items = parser.Parse(markdown);

            Assert.That(items, Has.Count.EqualTo(1));
            Assert.That(items[0].externalKey, Is.EqualTo("k:accent"));
            Assert.That(items[0].title, Is.EqualTo("Am\u00E9lioration FireBall"));
            Assert.That(items[0].body, Is.EqualTo("Port\u00E9e \u00E0 ajuster pour le h\u00E9ros."));
        }
    }
}

