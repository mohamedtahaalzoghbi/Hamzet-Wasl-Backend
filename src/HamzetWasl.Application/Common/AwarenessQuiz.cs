namespace HamzetWasl.Application.Common;

/// <summary>The awareness quiz volunteers take before field work. Questions live on the server so grading cannot be bypassed.</summary>
public static class AwarenessQuiz
{
    public sealed record Question(string Id, string Text, string[] Options, int Correct);

    public static readonly IReadOnlyList<Question> Questions =
    [
        new("q1", "عند مساعدة شخص كفيف في التنقل، ما التصرف الصحيح؟",
            ["الإمساك بذراعه وسحبه مباشرة", "تقديم ذراعك له ليختار الإمساك بها ووصف الطريق بهدوء", "المشي أمامه بصمت"], 1),
        new("q2", "في طلبات المساعدة، متى يُسمح ببدء محادثة مباشرة؟",
            ["بمجرد إرسال العرض", "بعد اختيار صاحب الطلب للعرض وتأكيد المتطوع (القبول المتبادل)", "في أي وقت عبر رقم الهاتف"], 1),
        new("q3", "عند التواصل مع شخص أصم أو ضعيف سمع دون مترجم إشارة:",
            ["التحدث بصوت مرتفع جداً", "استخدام نص واضح أو بطاقات التواصل والنظر إليه مباشرة", "الاكتفاء بالإشارة السريعة"], 1)
    ];

    /// <summary>The quiz is passed only when every question is answered correctly (same rule as the demo).</summary>
    public const decimal PassScore = 100m;
}
