namespace NS_tutorials.gi.cornell
{
    [EngineNS.Macross.TtMacross]
    [EngineNS.Macross.TtMacrossSign(RName_Name = "tutorials/gi/cornell/cornell.scene", RName_Type = EngineNS.RName.ERNameType.Game)]
    public partial class cornell : EngineNS.GamePlay.Scene.TtSceneMacrossBase
    {
        EngineNS.Macross.TtMacrossStackFrame mFrame_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackFrame(EngineNS.RName.GetRName("tutorials/gi/cornell/cornell.scene", EngineNS.RName.ERNameType.Game));
        EngineNS.Macross.TtMacrossStackTracer mStack_InitializeMacrossNodePropertyValues_3642530370 = new EngineNS.Macross.TtMacrossStackTracer();
        public override void InitializeMacrossNodePropertyValues()
        {
            if (EngineNS.Macross.TtMacrossPatch.Active && EngineNS.Macross.TtMacrossPatch.TryInvoke(0xD7AB7F1CACAECDACUL, this))
                return;
            using(var guard_InitializeMacrossNodePropertyValues = new EngineNS.Macross.TtMacrossStackGuard(mStack_InitializeMacrossNodePropertyValues_3642530370,mFrame_InitializeMacrossNodePropertyValues_3642530370))
            {
            }
        }
    }
}
