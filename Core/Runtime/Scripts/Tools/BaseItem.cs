using System.Collections;
using System.Collections.Generic;
using UnityEngine;

namespace Oxipital
{
    public class BaseItem : MonoBehaviour
    {
        //Kill routine
        internal float killProgress = 0;
        float timeAtKill = 0;
        float timeToKill = 0;


        virtual protected void Update()
        {
            if (timeToKill > 0)
            {
                //Debug.Log("killing");
                killProgress = (Time.time - timeAtKill) / timeToKill;
            }
        }

        /// <summary>Removes this item from the manager that spawned it (any item, not only the last one); the console's ×.</summary>
        public void Remove()
        {
            IItemRemover manager = transform.parent != null ? transform.parent.GetComponentInParent<IItemRemover>() : null;
            if (manager == null || !manager.RemoveItem(this)) kill(.1f);
        }

        virtual public void kill(float time = 0)
        {
            if (time == 0)
            {
                Destroy(gameObject);
                return;
            }

            timeAtKill = Time.time;
            timeToKill = time;
            killProgress = 0;
            Destroy(gameObject, timeToKill);
        }
    }
}
