using Oxipital;
using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace Oxipital
{
    /// <summary>A manager that can remove one of its items (not only the last one).</summary>
    public interface IItemRemover
    {
        bool RemoveItem(BaseItem item);
    }

    public class BaseManager<T> : BaseItem, IItemRemover where T : BaseItem
    {
        [Range(0,16)]
        [WholeNumber]
        [Tooltip("How many items. Golden Oxipital sets whole numbers (Chataigne can still ramp it); countTransition eases the changes.")]
        public float count = 1;

        [Min(0)]
        [Tooltip("Seconds to go from one item to the next when count changes: each one added or removed fades in or out over this time (0 = at once).")]
        public float countTransition = 0;

        // count eased by countTransition (negative = not started: takes count as is)
        float easedCount = -1;

        public GameObject itemPrefab;
        internal List<T> items;

        string itemName = "Item";

        public BaseManager(string itemName = "Item")
        {
            this.itemName = itemName;
        }

        virtual protected void OnEnable()
        {
            items = GetComponentsInChildren<T>().ToList();
        }

        override protected void Update()
        {
            base.Update();
            easedCount = easedCount < 0 || countTransition <= 0 ? count : Mathf.MoveTowards(easedCount, count, Time.deltaTime / countTransition);
            float target = activeCount;
            while (Mathf.Ceil(target) < items.Count) removeLastItem();
            while (Mathf.Ceil(target) > items.Count) addItem();
        }

        /// <summary>The count actually used: count, unless a subclass takes it from elsewhere (a slave dancer group takes its
        /// master's).</summary>
        protected virtual float activeCount => EasedCount;

        /// <summary>count, eased by countTransition (one item every countTransition seconds).</summary>
        protected float EasedCount => easedCount < 0 ? count : easedCount;

        virtual protected T addItem()
        {
            GameObject item = Instantiate(itemPrefab, transform);
            // The first free number: after a removal in the middle, "Force Group 2" can be free while 3 exists
            int number = items.Count + 1;
            for (int n = 1; n <= items.Count; n++)
            {
                bool used = false;
                foreach (T other in items) if (other != null && other.gameObject.name == itemName + " " + n) { used = true; break; }
                if (!used) { number = n; break; }
            }
            item.gameObject.name = itemName + " " + number;
            T result = item.GetComponent<T>();
            items.Add(result);
            return result;

        }

        /// <summary>Removes this item (fading out like the last one would) and lowers count by one, so the others stay.</summary>
        public bool RemoveItem(BaseItem item)
        {
            int index = items.IndexOf(item as T);
            if (index < 0) return false;
            items.RemoveAt(index);
            item.kill(getKillTime());
            count = Mathf.Max(0, count - 1);
            if (easedCount >= 0) easedCount = Mathf.Max(0, easedCount - 1);
            return true;
        }

        void removeLastItem()
        {
            if (items[items.Count - 1] != null) killLastItem();
            items.RemoveAt(items.Count - 1);
        }

        virtual protected void killLastItem() { 
            items[items.Count -1].kill(getKillTime()); 
        }


        //Virtual to override by child classes
        protected virtual float getKillTime() { return .1f; }

        public virtual float getCount()
    	{
            return count;
    	}
    }
}
