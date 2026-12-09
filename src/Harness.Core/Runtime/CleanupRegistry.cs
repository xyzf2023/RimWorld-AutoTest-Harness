using System;
using System.Collections.Generic;

namespace RimWorldAutoTestHarness.Runtime
{
    internal sealed class CleanupRegistry
    {
        private readonly Stack<Action> actions = new Stack<Action>();

        public void Register(Action action)
        {
            if (action == null)
            {
                throw new ArgumentNullException("action");
            }

            actions.Push(action);
        }

        public Exception ExecuteAll()
        {
            List<Exception> failures = null;

            while (actions.Count > 0)
            {
                Action action = actions.Pop();
                try
                {
                    action();
                }
                catch (Exception ex)
                {
                    if (failures == null)
                    {
                        failures = new List<Exception>();
                    }

                    failures.Add(ex);
                }
            }

            if (failures == null || failures.Count == 0)
            {
                return null;
            }

            return new AggregateException("One or more registered cleanup actions failed.", failures);
        }
    }
}
