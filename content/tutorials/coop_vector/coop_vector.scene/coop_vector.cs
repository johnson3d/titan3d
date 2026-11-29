namespace NS_tutorials.coop_vector
{
    [EngineNS.Macross.TtMacross]
    [EngineNS.Macross.TtMacrossSign(RName_Name = "tutorials/coop_vector/coop_vector.scene", RName_Type = EngineNS.RName.ERNameType.Game)]
    public partial class coop_vector : EngineNS.GamePlay.Scene.TtSceneMacrossBase
    {
        EngineNS.Macross.TtMacrossStackFrame mFrame_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackFrame(EngineNS.RName.GetRName("tutorials/coop_vector/coop_vector.scene", EngineNS.RName.ERNameType.Game));
        EngineNS.Macross.TtMacrossStackTracer mStack_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackTracer();
        public override void InitializeMacrossNodePropertyValues()
        {
            if (EngineNS.Macross.TtMacrossPatch.Active && EngineNS.Macross.TtMacrossPatch.TryInvoke(0xC1EF109A80371A34UL, this))
                return;
            using(var guard_InitializeMacrossNodePropertyValues = new EngineNS.Macross.TtMacrossStackGuard(mStack_InitializeMacrossNodePropertyValues_3642530370,mFrame_InitializeMacrossNodePropertyValues_3642530370))
            {
            }
        }
    }
}
