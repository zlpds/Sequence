// Takes crash reports from Sequence and files them as GitHub issues, so people don't need a GitHub account.
export default {
  async fetch(Request, Env) {
    if (Request.method !== "POST") {
      return new Response("Send a POST", { status: 405 });
    }

    const Address = Request.headers.get("CF-Connecting-IP") ?? "";
    if (Env.LIMITER && !(await Env.LIMITER.limit({ key: Address })).success) {
      return new Response("Too many reports, try again later", { status: 429 });
    }

    let Report;
    try {
      Report = await Request.json();
    } catch {
      return new Response("Not JSON", { status: 400 });
    }

    const Title = String(Report.title ?? "").slice(0, 200);
    const Body = String(Report.body ?? "").slice(0, 60000);
    if (!Title.startsWith("Crash: ") || Body.length < 20) {
      return new Response("Not a crash report", { status: 400 });
    }

    const Version = String(Report.version ?? "").replace(/[^0-9.]/g, "").slice(0, 20);
    const Reply = await fetch(`https://api.github.com/repos/${Env.REPOSITORY}/issues`, {
      method: "POST",
      headers: {
        Authorization: `Bearer ${Env.GITHUB_TOKEN}`,
        Accept: "application/vnd.github+json",
        "User-Agent": "sequence-crash-relay",
      },
      body: JSON.stringify({
        title: Title,
        body: `${Body}\n\n_Sent anonymously from Sequence ${Version}._`,
        labels: ["crash", "bug"],
      }),
    });

    if (!Reply.ok) {
      return new Response("GitHub refused the report", { status: 502 });
    }

    const Issue = await Reply.json();
    return Response.json({ url: Issue.html_url });
  },
};
