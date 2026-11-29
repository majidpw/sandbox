using System;
using UnityEngine;
namespace QuestSandbox {
public sealed class WorldButton:MonoBehaviour {
    public Action action; float last=-10;
    public void Press(){if(Time.unscaledTime-last<.45f)return;last=Time.unscaledTime;action?.Invoke();}
    void OnCollisionEnter(Collision c){if(c.gameObject.layer==8)Press();}
    void OnTriggerEnter(Collider c){if(c.gameObject.layer==8)Press();}
}
}
