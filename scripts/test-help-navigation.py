"""Run the real loader and iframe with fixture responses and no account or credentials."""
import os
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer
from pathlib import Path
import subprocess
import sys
import tempfile
from threading import Thread

root = Path(__file__).resolve().parents[1]
web = root / "Blabbo.Web/wwwroot"
frame = b"""<!doctype html>
<link rel="stylesheet" href="/widget/v1/comparison.css">
<div id="app" data-agent-id="test" data-page-session="1"></div>
<script>
window.fetch = async (url, options) => {
  if (url.endsWith('/sessions')) {
    const body = JSON.parse(options.body);
    if (body.helpView === 'viewer' && options.credentials === 'same-origin')
      return Response.json({reference:'opaque',accountHelp:true,conversationId:body.reference === 'opaque' ? 'test' : null});
  }
  if (url.endsWith('/help/history') && options.headers.Authorization === 'Help opaque') {
    const body = JSON.parse(options.body);
    if (body.action === 'enable') parent.historyEnabled = true;
    if (body.action === 'open') return Response.json({agentId:'one', expiresUtc:'2099-02-01T00:00:00Z',
      turns:[{question:'Historical question',answer:'<img src=x> Historical reply',test:'sample'}]});
    return Response.json({enabled:!!parent.historyEnabled,read:true,write:true,
      recent:parent.historyEnabled ? [{agentId:'one',id:'abc',title:'What did I spend?',excerpt:'<img src=x> Model spending',exchanges:2,updatedUtc:'2027-01-01T00:00:00Z'}] : []});
  }
  if (url.endsWith('/help/agents') && options.headers.Authorization === 'Help opaque')
    return Response.json({items:parent.duplicates ?
      [{id:'agent-11111111',name:'Support'}, {id:'agent-22222222',name:'support'}] :
      [{id:'one',name:'Only mine',published:true,enabled:true}]});
  if (url.endsWith('/help/agents/one/plan') && options.headers.Authorization === 'Help opaque') {
    const input = JSON.parse(options.body);
    const choices = {model:'Review model',instructions:'Review instructions',preview:'Preview',publish:'Publish'};
    if (input.action === 'improve' && input.reviewId === 'proof') return Response.json({
      id:'improve',version:null,goal:'Check sources',expires:'2099-01-01',before:[],
      evidence:'<b>untrusted source</b>',after:[{kind:'source',label:'Review coverage',state:'pending'}],
      fixes:{source:'Check coverage first'}});
    if (input.action === 'decision' && input.reviewId === 'improve' && !input.approve) {
      parent.improvementDeclined=true;
      return Response.json({declined:true});
    }
    if (input.action === 'decision' && input.reviewId === 'improve' && input.approve) {
      parent.workflow={version:'trial',goal:'Test privately',steps:['sample','compare'].map(kind=>({kind,label:kind,state:'pending'}))};
      return Response.json({choices,plan:{...parent.workflow,guide:{kind:'sample'}}});
    }
    if (input.action === 'samples') return Response.json({tests:[{name:'Guide',id:'example'}]});
    if (input.action === 'testReview') return Response.json({name:'Guide',question:input.test?.question || 'How?',expect:'cited',
      paid:input.reviewId==='example',cost:'Model unknown. Knowledge retrieval USD 0.001000',basis:'Historical benchmark 0 of 1 test turns priced.',model:'haiku',configuration:'private draft',id:input.test?'save':'run'});
    if (input.action === 'testDecision') {
      if (input.reviewId==='save' && input.approve) { parent.savedExample=true;return Response.json({saved:true,id:'example'}); }
      if (input.reviewId==='run' && !input.approve) { parent.cancelledRun=true;return Response.json({declined:true}); }
      if (input.reviewId==='run' && input.approve && parent.cancelledRun) return Response.json({
        id:'example',status:'Passed',answer:'**Juniper** \\u27e62\\u27e7 \\u27e61\\u27e7 \\u27e62\\u27e7 \\u27e69\\u27e7 `\\u27e61\\u27e7` [bad](javascript:alert) <img src=x>',
        citations:[{index:1,title:'notes.txt',kind:'knowledge-file',url:'https://secret.invalid',citedText:'Tuesday <b>literal</b>'},
          {index:2,title:'Reference',url:'javascript:alert(1)',citedText:'Excerpt'}]});
      throw Error('unexpected test execution');
    }
    if (input.action === 'corrections') return Response.json({options:{model:'Check saved catalog',publish:'Draft pending'}});
    if (input.action === 'correct') {
      if (input.steps.join()!=='model') throw Error('unexpected remediation');
      return Response.json({id:'correct',version:null,goal:'Fix model',expires:'2099-01-01',before:[],
        after:[{kind:'model',label:'Review model',state:'pending'},{kind:'preview',label:'Preview',state:'pending'}],
        fixes:{model:'Check saved catalog'}});
    }
    if (input.action === 'decision' && input.reviewId==='correct' && !input.approve) {
      parent.declinedFix=true;
      return Response.json({declined:true});
    }
    if (input.action === 'suggest') return Response.json({steps:['model','preview','publish']});
    if (input.action === 'save') parent.workflow = {goal:input.goal,version:'v1',steps:input.steps.map(kind =>
      ({kind,label:choices[kind],state:'pending',automatic:kind === 'publish'}))};
    if (input.action === 'progress') parent.workflow.steps.find(s=>s.kind === input.kind).state = input.state;
    if (input.action === 'revise') {
      const before = parent.workflow.steps;
      parent.revision = {id:'review',version:'v1',expires:'2099-01-01',goal:'Hosted <b>assistant</b>',before,
        after:[before[0],{kind:'hosted',label:'Hosted',state:'pending'},{...before[1],state:'pending'}]};
      return Response.json(parent.revision);
    }
    if (input.action === 'decision') {
      if (input.reviewId!=='review' || input.version!=='v1' || input.steps) throw Error('bad decision');
      if (input.approve) parent.workflow={version:'v2',steps:parent.revision.after,goal:parent.revision.goal,canRestore:true};
    }
    if (input.action === 'abandon') parent.workflow = null;
    const next = parent.workflow?.steps.find(s=>s.state==='pending');
    const guide = next && {kind:next.kind,question:'Check '+next.label,canAsk:next.kind!=='preview'};
    return Response.json({choices,plan:parent.workflow ? {...parent.workflow,guide} : null});
  }
  const hosted = 'ffffffff-ffff-ffff-ffff-fffffffffffe';
  if (url.endsWith('/help/agents/'+hosted+'/ask')) {
    const action = JSON.parse(options.body).text.split(' ')[0].toLowerCase();
    const review = {id:action,action:'hosted_'+action,agentId:hosted,agentName:'Portal',
      expires:new Date(Date.now()+600000),changes:[{field:'Integration',after:'Portal'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/'+hosted+'/decision')) {
    const decision = JSON.parse(options.body);
    parent.decisions.push(decision.approve);
    return Response.json({saved:decision.approve,resourceId:'portal',
      secret:decision.approve && decision.proposalId === 'issue' ? 'ad_host_fixture' : null});
  }
  const shared = 'ffffffff-ffff-ffff-ffff-ffffffffffff';
  if (url.endsWith('/help/agents/'+shared+'/ask')) {
    const review = {id:'shared-review',action:'shared',agentId:shared,agentName:'Update skill - welcome.md',
      expires:new Date(Date.now()+600000),changes:[{field:'Affected agents',before:'Live support',after:'Updated immediately'},
      {field:'Markdown',before:'Hello',after:'<b>Welcome</b>'}]};
    if (JSON.parse(options.body).text.startsWith('Discover')) Object.assign(review, {
      id:'discover',action:'discover',agentName:'Discover MCP tools',changes:[{field:'Destination',after:'https://example.org/mcp'}]});
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/'+shared+'/decision')) {
    const decision = JSON.parse(options.body);
    if (decision.proposalId === 'discover') {
      parent.decisions.push(decision.approve);
      return Response.json({saved:decision.approve,page:'Connections',resourceId:'demo',ok:true,
        message:'Connected.',tools:[{name:'lookup',description:'<img src=x>'}]});
    }
    if (decision.proposalId !== 'shared-review' || Object.keys(decision).length !== 2) return Response.error();
    parent.decisions.push(decision.approve);
    return Response.json({saved:decision.approve,page:'Skills',resourceId:'welcome'});
  }
  const create = '00000000-0000-0000-0000-000000000000';
  if (url.endsWith('/help/agents/'+create+'/ask')) {
    const review = {id:'batch',action:'create',agentId:create,agentName:'Support Buddy',expires:new Date(Date.now()+600000),
      changes:[{field:'Model',before:'',after:'Haiku'},{field:'Color',before:'',after:'#2563EB'},{field:'Library',before:'',after:'Pilot'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/'+create+'/decision')) {
    const decision = JSON.parse(options.body);
    if (decision.proposalId !== 'batch' || Object.keys(decision).length !== 2) return Response.error();
    parent.decisions.push(decision.approve);
    return Response.json({saved:decision.approve,agentId:'buddy'});
  }
  if (url.endsWith('/help/agents/one/decision')) {
    const decision = JSON.parse(options.body);
    if (['publish','enable','disable','delete'].includes(decision.proposalId)) {
      if (decision.proposalId === 'delete' && decision.confirmName !== 'Only mine') return Response.error();
      parent.decisions.push(decision.approve);
      return Response.json({saved:decision.approve,name:'Only mine',enabled:decision.proposalId === 'enable'});
    }
    if (decision.proposalId !== 'review' || Object.keys(decision).length !== 2) return Response.error();
    parent.decisions.push(decision.approve);
    return Response.json({saved:decision.approve});
  }
  if (url.endsWith('/help/agents/one/ask')) parent.lastQuestion = JSON.parse(options.body);
  if (url.endsWith('/help/agents/one/ask') && parent.lastQuestion.text === 'Approve guide') {
    const review = {id:'review',action:'approve',agentId:'one',agentName:'Only mine',expires:new Date(Date.now()+600000),
      changes:[{field:'Source',before:'Private in draft',after:'guide.md'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/one/ask') && /^(publish|enable|disable|delete)$/.test(JSON.parse(options.body).text)) {
    const action = JSON.parse(options.body).text;
    const review = {id:action,action,agentId:'one',agentName:'Only mine',expires:new Date(Date.now()+600000),
      changes:[{field:'Availability',before:'Disabled',after:action === 'enable' ? 'Enabled' : 'Disabled'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/one/ask') && JSON.parse(options.body).text === 'Assign lookup') {
    const review = {id:'review',action:'binding',agentId:'one',agentName:'Only mine',expires:new Date(Date.now()+600000),
      changes:[{field:'HTTP tool - lookup',before:'Unassigned',after:'Enabled with confirmation'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/one/ask') && JSON.parse(options.body).text === 'Change title') {
    const review = {id:'review',agentId:'one',agentName:'Only mine',expires:new Date(Date.now()+600000),
      changes:[{field:'Widget title',before:'Original',after:'<b>Proposed</b>'}]};
    return new Response('event: draft.review\\ndata: '+JSON.stringify(review)+'\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/one/ask') && parent.lastQuestion.text.startsWith('Analytics')) {
    const path = parent.lastQuestion.text === 'Analytics' ? '/Agents/Analytics/one?Days=7&Traffic=visitor&Mode=widget' :
      '/Agents/Feedback/foreign';
    return new Response('event: text.delta\\ndata: {"text":"traffic summary"}\\n\\nevent: analytics.view\\ndata: '+
      JSON.stringify({path,findingId:'proof'})+'\\n\\nevent: message.completed\\ndata: {}\\n\\n', {headers:{'Content-Type':'text/event-stream'}});
  }
  if (url.endsWith('/help/agents/one/ask') && parent.lastQuestion.text.startsWith('Diagnose my agent'))
    return new Response('event: text.delta\\ndata: {"text":"**Configuration check**","diagnostic":true}\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  if (url.endsWith('/help/agents/one/ask') && options.headers.Authorization === 'Help opaque')
    return new Response('event: text.delta\\ndata: {"text":"private answer"}\\n\\n',
      {headers:{'Content-Type':'text/event-stream'}});
  if (url.endsWith('/messages') && options.headers.Authorization === 'Help opaque')
    return Response.json({messages:[{role:'user',text:'restored question'}]});
  if (url.endsWith('/turns')) return new Response('event: text.delta\\ndata: {"text":"model upload"}\\n\\n',
    {headers:{'Content-Type':'text/event-stream'}});
  return Response.json({token:'fixture',id:'test',appearance:{title:'Fixture'}});
};
</script>
<script src="/widget/v1/vendor/marked.min.js"></script>
<script src="/widget/v1/vendor/purify.min.js"></script>
<script src="/widget/v1/comparison.js"></script>
<script src="/widget/v1/embed.js"></script>"""
reading = b"""<!doctype html>
<link rel="stylesheet" href="/widget/v1/embed.css">
<div id="app" data-agent-id="reading" data-page-session="1"></div>
<script>window.fetch = parent.fixture; window.requestAnimationFrame = fn => setTimeout(fn, 0);
window.cancelAnimationFrame = clearTimeout;</script>
<script src="/widget/v1/vendor/marked.min.js"></script>
<script src="/widget/v1/vendor/purify.min.js"></script>
<script src="/widget/v1/embed.js"></script>"""
files = {"/reading": (root / "tests/widget-reading.html").read_bytes(),
         "/embed/docked": reading, "/embed/fullscreen": reading,
         "/": (root / "tests/help-navigation.html").read_bytes(),
         "/embed/help": frame, "/embed/customer": frame}
for asset in ["widget/v1/comparison.js", "widget/v1/comparison.css", "js/console.js", "js/help-navigation.js", "widget/v1/embed.js", "widget/v1/blabbo.js",
              "widget/v1/embed.css", "widget/v1/vendor/marked.min.js", "widget/v1/vendor/purify.min.js"]:
    files["/" + asset] = (web / asset).read_bytes()


class Handler(BaseHTTPRequestHandler):
    def do_GET(self):
        path = self.path.split("?")[0]
        if path not in files:
            self.send_error(404)
            return
        self.send_response(200)
        self.send_header("Content-Type", "text/javascript" if path.endswith(".js") else
                         "text/css" if path.endswith(".css") else "text/html")
        self.end_headers()
        self.wfile.write(files[path])


chrome = os.environ.get("CHROME_BIN") or (
    "/Applications/Google Chrome.app/Contents/MacOS/Google Chrome" if sys.platform == "darwin" else "google-chrome")
with ThreadingHTTPServer(("127.0.0.1", 0), Handler) as server, tempfile.TemporaryDirectory() as profile:
    Thread(target=server.serve_forever, daemon=True).start()
    for page, size in [("", "800,600"), ("reading", "1280,900"), ("reading", "400,600")]:
        dom = subprocess.check_output([chrome, "--headless", "--disable-background-networking", "--no-first-run",
            "--user-data-dir=" + profile, "--window-size=" + size, "--virtual-time-budget=6000", "--dump-dom",
            f"http://127.0.0.1:{server.server_port}/{page}"], text=True, timeout=45)
        result = next(line for line in dom.splitlines() if '<output id="result">' in line)
        print(page or "navigation", size, result)
        if ">PASS</output>" not in result:
            sys.exit(1)
    server.shutdown()
