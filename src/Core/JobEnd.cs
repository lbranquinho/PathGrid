using System;

namespace PathGrid.Core
{
    // Avisa uma vez cada vez que um trabalho chega ao fim (Finished ou Cancelled). Um trabalho pode terminar mais de uma
    // vez: depois de resolver conflitos ou repetir erros ele roda outra passada e termina de novo.
    public static class JobEnd
    {
        sealed class Watcher
        {
            public readonly object Sync = new object();
            public bool AtEnd;
        }

        // onEnd roda na thread que percebeu o fim (a do trabalho, ou a de quem cancelou); a de quem chama Watch se o
        // trabalho já tinha terminado. Uma falha de onEnd é ignorada: o trabalho não pode parar por causa dela.
        public static void Watch(Job job, Action<Job> onEnd)
        {
            if (job == null) throw new ArgumentNullException("job");
            if (onEnd == null) throw new ArgumentNullException("onEnd");
            var w = new Watcher();
            Action check = delegate
            {
                bool fire = false;
                lock (w.Sync)
                {
                    // lido sob o cadeado: dois avisos simultâneos não trocam de ordem entre ler o estado e anotá-lo
                    JobState s = job.Snapshot().State;
                    bool end = s == JobState.Finished || s == JobState.Cancelled;
                    if (end && !w.AtEnd) fire = true;
                    w.AtEnd = end;
                }
                if (!fire) return;
                try { onEnd(job); }
                catch (Exception) { }
            };
            job.StateChanged += check;
            check();   // pode ter terminado antes de alguém escutar
        }
    }
}
