"""Private, line-delimited JSON host. Run only explicitly trusted scripts."""
import ast
import inspect
import json
import sys
import traceback
from types import ModuleType, SimpleNamespace as NS

wire = sys.stdout
class Log:
    text = ""
    def write(self, message):
        self.text = (self.text + message)[-500:]
        return len(message)
    def flush(self): pass

log = Log()
sys.stdout = log
instances = {}
types = NS(JoystickAxis="axis", JoystickButton="button", JoystickHat="hat",
           JoystickAxisInput="axis", Axis="axis", Button="button", Hat="hat")
variables = dict(IntegerVariable=0, FloatVariable=0.0, BoolVariable=False,
                 StringVariable="", ModeVariable="Default", setting="")
ports = {"PhysicalInputVariable": "input", "VirtualInputVariable": "output",
         "input": "input", "output": "output"}
directions = [(0,1),(1,1),(1,0),(1,-1),(0,-1),(-1,-1),(-1,0),(-1,1)]

def fields(code):
    tree = ast.parse(code, "<script>")
    compile(tree, "<script>", "exec")
    result = {}
    modern = any(isinstance(n,ast.ImportFrom) and (n.module=="gremlin.user_script" or
                 n.module=="gremlin" and any(a.name=="user_script" for a in n.names)) for n in tree.body)
    for stmt in tree.body:
        call = getattr(stmt, "value", None)
        if not isinstance(call, ast.Call):
            continue
        fn = ast.unparse(call.func).split(".")[-1]
        kw = {k.arg:k.value for k in call.keywords}
        def arg(key, i, fallback):
            node = kw.get(key, call.args[i] if len(call.args)>i else None)
            return fallback if node is None else ast.literal_eval(node)
        if fn in ("KeyboardVariable","LogicalDeviceVariable"):
            if arg("is_optional",2,False) is True:
                result[arg("name",0,None)] = ["unavailable",[],fn]
                continue
            raise ValueError("Unsupported Gremlin feature: "+fn)
        if fn not in variables and fn not in ports and fn!="SelectionVariable":
            if fn.endswith("Variable"): raise ValueError("Unsupported Gremlin feature: "+fn)
            continue
        name = arg("label" if "label" in kw else "name",0,None)
        if not isinstance(name,str) or not name or name in result:
            raise ValueError("Use unique literal names for script settings")
        if fn=="SelectionVariable":
            options = arg("option_list",3 if modern else 2,[])
            result[name] = ["selection",options,options[arg("default_index",4 if modern else 3,0)]]
        elif fn in ports:
            kinds = [arg("kind",1,"button")] if fn in ("input","output") else [
                getattr(types,n.attr) for n in ast.walk(call) if isinstance(n,ast.Attribute) and hasattr(types,n.attr)]
            if any(k not in ("axis","hat","button") for k in kinds):
                raise ValueError("Choose axis, button or hat")
            result[name] = [ports[fn], kinds or ["button","axis","hat"], ""]
        else:
            default = arg("initial_value" if "initial_value" in kw else "default",
                          1 if fn=="setting" else 3 if modern else 2,variables[fn])
            if fn=="ModeVariable": default = "Default"
            if default is None: default = variables[fn]
            kind = {"IntegerVariable":"int","FloatVariable":"float","BoolVariable":"bool",
                    "StringVariable":"str","ModeVariable":"str"}.get(fn,type(default).__name__)
            if kind not in ("str","float","int","bool"): raise ValueError("Unsupported setting type")
            result[name] = [kind,[],str(default)]
    return result

class Output:
    def __init__(self, port):
        self.vjoy_id, self.input_type, self.input_id = port
        self.reset()
    def reset(self):
        self.value = 0
        self.is_pressed = False
        self.direction = (0,0)
    def remap(self,value):
        setattr(self,dict(axis="value",button="is_pressed",hat="direction")[self.input_type],value)
    def read(self):
        if self.input_type=="button": return int(bool(self.is_pressed))
        if self.input_type=="axis": return float(self.value)
        return -1 if tuple(self.direction)==(0,0) else directions.index(tuple(self.direction))*4500

class Input:
    def __init__(self,port):
        self.device_guid,self.input_type,self.input_id = port
        self.value = None
        self.callbacks = []
    def create_decorator(self,mode):
        def register(kind,index):
            if kind!=self.input_type or index!=self.input_id:
                raise ValueError("Decorator must match the configured physical input")
            def decorate(fn):
                args = list(inspect.signature(fn).parameters)
                if args not in (["event"],["event","vjoy"]):
                    raise ValueError("Supported callback arguments are event and optional vjoy")
                self.callbacks.append((getattr(mode,"value",mode),fn,len(args)))
                return fn
            return decorate
        return NS(**{k:lambda i,k=k:register(k,i) for k in ("axis","button","hat")})
    def decorator(self,mode):
        return getattr(self.create_decorator(mode),self.input_type)(self.input_id)

class Instance:
    def __init__(self,s):
        self.name = s["name"]
        self.inputs = {n:Input(p) for n,p in s["inputs"].items()}
        self.outputs = {n:Output(p) for n,p in s["outputs"].items()}
        self.ctx = NS(settings={},inputs=self.inputs,outputs=self.outputs,dt=0,mode=None)
        def lookup(items):
            return lambda name=None,*a,**kw:items[name or kw.get("label")]
        for n,(kind,_,default) in fields(s["code"]).items():
            if kind in ports or kind=="unavailable": continue
            value = s["settings"].get(n,default)
            self.ctx.settings[n] = dict(int=int,float=float,str=str,selection=str,bool=lambda v:v.lower()=="true")[kind](value)
        def variable(name=None,*a,**kw): return NS(value=self.ctx.settings[name or kw.get("label")])
        def unavailable(*args,**kwargs):
            return NS(value=None,decorator=lambda mode:lambda fn:fn)
        vcp = ModuleType("vcp")
        vcp.input,vcp.output,vcp.setting = map(lookup,(self.inputs,self.outputs,self.ctx.settings))
        gremlin = ModuleType("gremlin")
        plugin = ModuleType("gremlin.user_plugin")
        plugin.SelectionVariable = variable
        plugin.KeyboardVariable = plugin.LogicalDeviceVariable = unavailable
        plugin.gremlin = gremlin
        plugin.InputType = types
        for key in variables:
            if key!="setting": setattr(plugin,key,variable)
        plugin.PhysicalInputVariable,plugin.VirtualInputVariable = vcp.input,vcp.output
        gremlin.user_plugin = gremlin.user_script = plugin
        gremlin.common = gremlin.types = NS(InputType=types, Event=NS, HatDirection=NS(to_enum=tuple))
        self.modules = {"vcp":vcp,"gremlin":gremlin,"gremlin.common":gremlin.common,
                            "gremlin.types":gremlin.types,"gremlin.user_plugin":plugin,"gremlin.user_script":plugin}
        sys.modules.update(self.modules)
        self.env = {"__name__":"vcp_script"}
        exec(compile(s["code"],self.name,"exec"),self.env)
        self.transform = self.env.get("transform")
        self.frame = self.env.get("on_frame")
        if not s["stack"] and not self.inputs and not self.outputs:
            raise ValueError("Declare at least one physical input or vJoy output")
        if s["stack"] and not callable(self.transform):
            raise ValueError("Stack steps need def transform(value, ctx)")
        if not s["stack"] and not callable(self.frame) and not any(i.callbacks for i in self.inputs.values()):
            raise ValueError("Expected on_frame(ctx) or a supported Gremlin decorator")
    def __getitem__(self,device):
        def port(kind,index):
            for p in self.outputs.values():
                if (device,kind,index)==(p.vjoy_id,p.input_type,p.input_id): return p
            raise ValueError("Declare each vJoy destination with VirtualInputVariable")
        return NS(**{k:lambda i,k=k:port(k,i) for k in ("axis","button","hat")})
    def run(self,r):
        sys.modules.update(self.modules)
        changed = self.ctx.mode!=r["mode"]
        self.ctx.mode,self.ctx.dt = r["mode"],r["dt"]
        if "value" in r: return float(self.transform(r["value"],self.ctx))
        if changed or r["values"] is None:
            for p in self.outputs.values(): p.reset()
            for p in self.inputs.values(): p.value = None
            if r["values"] is None: return {}
        events = []
        for n,v in r["values"].items():
            p = self.inputs[n]
            if p.input_type=="hat": v = (0,0) if v<0 else directions[round(v/4500)%8]
            if p.input_type=="button": v = bool(v)
            if p.value==v: continue
            p.value = v
            event = NS(value=v,is_pressed=bool(v),identifier=p.input_id,event_type=p.input_type,device_guid=p.device_guid)
            for mode,fn,count in p.callbacks:
                if mode==self.ctx.mode: events.append((fn,(event,self)[:count]))
        for fn,args in events: fn(*args)
        if self.frame: self.frame(self.ctx)
        return {n:p.read() for n,p in self.outputs.items()}

for line in sys.stdin:
    try:
        log.text = ""
        req = json.loads(line)
        if "inspect" in req: result = fields(req["inspect"])
        elif "code" in req:
            instances[req["id"]] = Instance(req)
            result = True
        else: result = instances[req["id"]].run(req)
        reply = json.dumps({"result":result,"log":log.text.strip()},allow_nan=False)
    except BaseException as e:
        loc = traceback.extract_tb(e.__traceback__)[-1]
        reply = json.dumps({"error":f"{loc.filename}:{loc.lineno}  {type(e).__name__}: {e}"[:1000]})
    print(reply,file=wire,flush=True)
