namespace EngineNS.Bricks.CodeBuilder
{
    // 只决定是否标记，签名和入口由 Roslyn 编译后的 Weaver 统一生成。
    public static class TtMacrossHotfixPolicy
    {
        public static bool CanPatch(TtClassDeclaration cls, TtMethodDeclaration method)
        {
            return cls != null && !cls.IsStruct && string.IsNullOrEmpty(method.RawBodyCode) &&
                method.AsyncType == TtMethodDeclaration.EAsyncType.None && method.Host == null && !method.IsUnsafe;
        }
    }
}
