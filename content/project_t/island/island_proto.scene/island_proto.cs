namespace NS_project_t.island
{
    [EngineNS.Macross.TtMacross]
    [EngineNS.Macross.TtMacrossSign(RName_Name = "project_t/island/island_proto.scene", RName_Type = EngineNS.RName.ERNameType.Game)]
    public partial class island_proto : EngineNS.GamePlay.Scene.TtSceneMacrossBase
    {
        EngineNS.Macross.TtMacrossStackFrame mFrame_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackFrame(EngineNS.RName.GetRName("project_t/island/island_proto.scene", EngineNS.RName.ERNameType.Game));
        EngineNS.Macross.TtMacrossStackTracer mStack_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackTracer();
        public override void InitializeMacrossNodePropertyValues()
        {
            if (EngineNS.Macross.TtMacrossPatch.Active && EngineNS.Macross.TtMacrossPatch.TryInvoke(0xF6224DEEBA794374UL, this))
                return;
            using(var guard_InitializeMacrossNodePropertyValues = new EngineNS.Macross.TtMacrossStackGuard(mStack_InitializeMacrossNodePropertyValues_3642530370,mFrame_InitializeMacrossNodePropertyValues_3642530370))
            {
            }
        }
    }
}
