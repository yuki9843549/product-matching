namespace ProductMatcher.Core;

internal static class VectorMath
{
    /// <summary>長さ1のベクトルどうしの掛け算。意味の近さ（コサイン類似度）になる。</summary>
    public static float Dot(float[] a, float[] b)
    {
        var sum = 0f;
        for (var i = 0; i < a.Length; i++)
        {
            sum += a[i] * b[i];
        }
        return sum;
    }
}
