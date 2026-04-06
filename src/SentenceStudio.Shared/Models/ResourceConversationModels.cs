using System.ComponentModel;

namespace SentenceStudio.Shared.Models;

public class ResourceConversationPack
{
    [Description("Short title of the learning resource or text being discussed.")]
    public string ResourceTitle { get; set; } = string.Empty;

    [Description("Two or three sentence summary of the resource in the learner's native language or simple teaching language.")]
    public string ResourceSummary { get; set; } = string.Empty;

    [Description("Core topics or ideas from the resource that are worth discussing.")]
    public List<ResourceConversationTopic> Topics { get; set; } = new();

    [Description("Words, phrases, expressions, and short sentences that are worth teaching from the resource.")]
    public List<ResourceConversationTeachingPoint> TeachingPoints { get; set; } = new();

    [Description("Simple understanding checks that confirm whether the learner followed the resource.")]
    public List<ResourceConversationComprehensionCheck> ComprehensionChecks { get; set; } = new();

    [Description("Real-life follow-up prompts that transfer the resource topic into the learner's own experience.")]
    public List<ResourceConversationTransferPrompt> TransferPrompts { get; set; } = new();
}

public class ResourceConversationTopic
{
    [Description("Stable identifier for this topic, such as main-idea or travel-routine.")]
    public string Id { get; set; } = string.Empty;

    [Description("Short label for the topic.")]
    public string Label { get; set; } = string.Empty;

    [Description("Why this topic matters in the resource or why it is useful to talk about.")]
    public string WhyItMatters { get; set; } = string.Empty;
}

public class ResourceConversationTeachingPoint
{
    [Description("Stable identifier for this teaching point.")]
    public string Id { get; set; } = string.Empty;

    [Description("Reusable word, phrase, expression, sentence pattern, or short sentence from the resource.")]
    public string Item { get; set; } = string.Empty;

    [Description("Meaning or explanation in the learner's native language.")]
    public string Meaning { get; set; } = string.Empty;

    [Description("Type of item, for example word, phrase, expression, sentence-pattern, or sentence.")]
    public string Kind { get; set; } = string.Empty;

    [Description("Useful example line from the resource that shows this item in context.")]
    public string Example { get; set; } = string.Empty;

    [Description("Difficulty hint such as easier, core, or stretch.")]
    public string Difficulty { get; set; } = string.Empty;
}

public class ResourceConversationComprehensionCheck
{
    [Description("Stable identifier for this understanding check.")]
    public string Id { get; set; } = string.Empty;

    [Description("Question or prompt that checks whether the learner understood the resource.")]
    public string Prompt { get; set; } = string.Empty;

    [Description("Key idea the learner should mention or understand.")]
    public string ExpectedIdea { get; set; } = string.Empty;
}

public class ResourceConversationTransferPrompt
{
    [Description("Stable identifier for this real-life transfer prompt.")]
    public string Id { get; set; } = string.Empty;

    [Description("Short label for the real-life angle or scenario.")]
    public string Scenario { get; set; } = string.Empty;

    [Description("Why this real-life scenario connects well to the resource.")]
    public string WhyItFits { get; set; } = string.Empty;

    [Description("Natural conversation question that invites the learner to talk about their own life.")]
    public string Prompt { get; set; } = string.Empty;
}

public class ResourceConversationState
{
    [Description("Learning resource identifier for the active lesson.")]
    public string ResourceId { get; set; } = string.Empty;

    [Description("Target language used for this conversation.")]
    public string TargetLanguage { get; set; } = string.Empty;

    [Description("Pack of lesson topics, teaching points, and discussion prompts for this resource.")]
    public ResourceConversationPack Pack { get; set; } = new();

    [Description("Current adaptive lesson mode, such as warm_up, teach, check_understanding, transfer_to_real_life, clarify, recycle, simplify, or deepen.")]
    public string CurrentMode { get; set; } = "warm_up";

    [Description("Current difficulty direction, such as easier, steady, or harder.")]
    public string Difficulty { get; set; } = "steady";

    [Description("Internal learner signal based on the latest reply, such as struggling, partial, solid, or ready_to_transfer.")]
    public string LearnerSignal { get; set; } = "new_session";

    [Description("Identifier of the current focus item or topic.")]
    public string? CurrentFocusId { get; set; }

    [Description("Short user-facing label for the current focus item or topic.")]
    public string? CurrentFocusLabel { get; set; }

    [Description("Hidden teaching note that explains why the current focus was chosen.")]
    public string? TeacherNote { get; set; }

    [Description("Suggested short learner replies in the target language.")]
    public List<string> SuggestedReplies { get; set; } = new();

    [Description("Teaching point identifiers already covered well enough in this session.")]
    public List<string> CompletedTeachingPointIds { get; set; } = new();

    [Description("Understanding check identifiers already covered in this session.")]
    public List<string> CompletedCheckPointIds { get; set; } = new();

    [Description("Topic identifiers already discussed in this session.")]
    public List<string> CoveredTopicIds { get; set; } = new();

    [Description("Number of assistant turns completed in this session.")]
    public int TurnCount { get; set; }
}

public class ResourceConversationTurnResponse
{
    [Description("Natural assistant reply shown to the learner.")]
    public string Message { get; set; } = string.Empty;

    [Description("Next adaptive lesson mode, such as teach, check_understanding, transfer_to_real_life, clarify, recycle, simplify, or deepen.")]
    public string CurrentMode { get; set; } = "teach";

    [Description("Current difficulty direction, such as easier, steady, or harder.")]
    public string Difficulty { get; set; } = "steady";

    [Description("Internal learner signal based on the learner's latest reply.")]
    public string LearnerSignal { get; set; } = "partial";

    [Description("Identifier of the teaching point, topic, or prompt that should stay in focus next.")]
    public string? CurrentFocusId { get; set; }

    [Description("Short user-facing label for the current focus.")]
    public string? CurrentFocusLabel { get; set; }

    [Description("Hidden teaching note about why the next focus was chosen.")]
    public string? TeacherNote { get; set; }

    [Description("Two or three short suggested learner replies in the target language.")]
    public List<string> SuggestedReplies { get; set; } = new();

    [Description("Teaching point identifiers that can now be considered covered for this session.")]
    public List<string> CompletedTeachingPointIds { get; set; } = new();

    [Description("Understanding check identifiers that can now be considered completed for this session.")]
    public List<string> CompletedCheckPointIds { get; set; } = new();

    [Description("Topic identifiers that were meaningfully covered in this turn.")]
    public List<string> CoveredTopicIds { get; set; } = new();
}

public class ResourceConversationSession
{
    public string ConversationId { get; set; } = string.Empty;
    public string OpeningMessage { get; set; } = string.Empty;
    public ResourceConversationState State { get; set; } = new();
}

public class ResourceConversationExchangeResult
{
    public string ConversationId { get; set; } = string.Empty;
    public string Message { get; set; } = string.Empty;
    public ResourceConversationState State { get; set; } = new();
}
