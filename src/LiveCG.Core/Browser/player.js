/* LiveCG-EFF · SunjooAn. Local PNG/Canvas runtime; no network, server, or media loop. */
"use strict";
(() => {
    const data = window.LIVECG_DATA;
    const canvas = document.getElementById("livecg");
    const ctx = canvas.getContext("2d");
    canvas.width = data.width; canvas.height = data.height;
    const images = new Map(), buffers = new Map();
    const assets = new Map(data.assets.map(a => [a.id, a]));
    const plan = data.plan, fps = data.fps;
    const A = plan.introFrames / fps, B = plan.loopEndFrame / fps, END = plan.endFrame / fps, LOOP = B - A;
    const REST=(plan.restFrames??0)/fps, CYCLE=LOOP+REST;
    const entrances = new Set(["FadeIn", "RiseIn", "ZoomIn", "ZoomOutIn", "WipeRight", "WipeFromRight", "WipeFromTop", "WipeFromBottom", "FallIn", "Typewriter", "Fragments", "TearIn", "CardFlip", "InkSpread", "FocusPull", "EchoTrail", "CenterCurtain", "VenetianShutter", "IrisOpen", "CharacterRotateRise", "SplitConverge", "TileAssemble", "StampImpact", "SpringDigitDrop", "SideTabSlide"]);
    const revealEntrances = new Set(["CardFlip", "InkSpread", "FocusPull", "EchoTrail", "CenterCurtain", "VenetianShutter", "IrisOpen", "CharacterRotateRise", "SplitConverge", "TileAssemble", "SpringDigitDrop"]);
    const needsLayer = k => entrances.has(k) || ["Zoom", "Bounce", "Shake", "Float", "DigitRoll", "UserMotion", "PopReturn", "Squash", "Blink", "Wave", "HeartbeatPulse"].includes(k);
    const clamp = (v, a = 0, b = 1) => Math.min(b, Math.max(a, v));
    const image = name => images.get(name);
    const power = c => ({VeryWeak:.18,Weak:.55,Medium:1,Strong:1.65,VeryStrong:2.4}[c.options.strength] ?? 1) * (c.options.strengthScale ?? 1);
    const holds = k => ["TravelRoute", "StrikeThrough", "PaperCorner", "MarkerSwipe", "UrgencyGauge"].includes(k);
    const retired = new Set(["Sparkle", "Highlight", "Underline"]);
    const newEffects = new Set(data.newEffects ?? []);
    const blank = (key, w, h) => {
        let c = buffers.get(key);
        if (!c) { c = document.createElement("canvas"); buffers.set(key, c); }
        if (c.width !== w || c.height !== h) { c.width = w; c.height = h; }
        const x = c.getContext("2d"); x.resetTransform(); x.globalAlpha = 1; x.globalCompositeOperation = "source-over";
        x.filter = "none"; x.clearRect(0, 0, w, h); return c;
    };
    const copy = (key, source) => { const c = blank(key, source.width, source.height); c.getContext("2d").drawImage(source, 0, 0); return c; };
    function typewriter(x, source, p) {
        const count = clamp(Math.round(source.width / Math.max(1, source.height * .62)), 1, 48), visible = clamp(p) * count;
        const opacity=x.globalAlpha;
        for (let i = 0; i < count; i++) { const alpha=clamp(visible-i); if(alpha<=0)continue; const left=i*source.width/count,right=(i+1)*source.width/count;x.globalAlpha=opacity*alpha;x.drawImage(source,left,0,right-left,source.height,left-1,0,right-left+2,source.height); }
        x.globalAlpha=opacity;
    }
    function drawEntrance(x, source, kind, p, pow, left = 0, top = 0) {
        const w=source.width,h=source.height,e=1-(1-clamp(p))**3,alpha=x.globalAlpha;
        if(kind==="CardFlip"){
            const scale=Math.max(.015,Math.sin(e*Math.PI*.5));x.save();x.translate(left+w*.5,top);x.scale(scale,1);x.translate(-left-w*.5,-top);x.drawImage(source,left,top,w,h);x.restore();return;
        }
        if(kind==="CharacterRotateRise"){
            const count=clamp(Math.round(w/Math.max(1,h*.62)),1,48),visible=clamp(p)*count;
            for(let i=0;i<count;i++){const local=clamp(visible-i);if(local<=0)continue;const eased=1-(1-local)**3,l=i*w/count,r=(i+1)*w/count,sw=r-l,offset=(1-eased)*h*.58,angle=(1-eased)*(i%2===0?-78:78);x.save();x.globalAlpha=alpha*eased;x.translate(left+l+sw*.5,top+h*.5+offset);x.rotate(angle*Math.PI/180);x.drawImage(source,l,0,sw,h,-sw*.5,-h*.5,sw,h);x.restore();}return;
        }
        if(kind==="SplitConverge"){
            const eased=1-(1-clamp(p))**3,middle=w*.5,half=w-middle,travel=w*(1-eased);x.save();x.globalAlpha=alpha*eased;x.drawImage(source,0,0,middle,h,left-travel,top,middle,h);x.drawImage(source,middle,0,half,h,left+middle+travel,top,half,h);x.restore();return;
        }
        if(kind==="TileAssemble"){
            const columns=6,rows=4,total=columns*rows;
            for(let row=0;row<rows;row++)for(let column=0;column<columns;column++){const index=row*columns+column,order=(index*17+5)%total,start=order/total*.48,local=clamp((p-start)/.52);if(local<=0)continue;const eased=1-(1-local)**3,l=column*w/columns,r=(column+1)*w/columns,t=row*h/rows,b=(row+1)*h/rows,tw=r-l,th=b-t,dx=((order*13%11)-5)*w*.045*pow*(1-eased),dy=((order*7%9)-4)*h*.075*pow*(1-eased),rotation=((order%2===0)?-1:1)*(24+(order%4)*5)*(1-eased),sx=Math.max(.025,Math.sin((.08+.92*eased)*Math.PI*.5));x.save();x.globalAlpha=alpha*eased;x.translate(left+l+tw*.5+dx,top+t+th*.5+dy);x.rotate(rotation*Math.PI/180);x.scale(sx,.78+.22*eased);x.drawImage(source,l,t,tw,th,-tw*.5,-th*.5,tw,th);x.restore();}
            return;
        }
        if(kind==="SpringDigitDrop"){
            const count=clamp(Math.round(w/Math.max(1,h*.58)),1,16);
            for(let i=0;i<count;i++){const start=i/count*.45,local=clamp((p-start)/.55);if(local<=0)continue;const overshoot=local>=.999?1:1-Math.exp(-6.5*local)*Math.cos(local*Math.PI*2.5),l=i*w/count,r=(i+1)*w/count,cw=r-l,offsetY=-(1-overshoot)*h*(.75+.3*pow);x.save();x.globalAlpha=alpha*clamp(local*3.5);x.drawImage(source,l,0,cw,h,left+l,top+offsetY,cw,h);x.restore();}
            return;
        }
        if(kind==="FocusPull"){
            x.filter=`blur(${Math.max(0,h*.055*pow*(1-e))}px)`;x.drawImage(source,left,top,w,h);x.filter="none";return;
        }
        if(kind==="EchoTrail"){
            const travel=w*.13*pow*(1-e);for(let i=3;i>=1;i--){x.globalAlpha=alpha*e*(.11+i*.055);x.drawImage(source,left-travel*i/3,top,w,h);}x.globalAlpha=alpha*e;x.drawImage(source,left,top,w,h);x.globalAlpha=alpha;return;
        }
        x.save();
        if(kind==="InkSpread"){
            const radius=Math.hypot(w,h)*.55*(1-(1-clamp(p))**2.2);x.beginPath();for(let i=0;i<48;i++){const a=Math.PI*2*i/48,rough=1+(.035*Math.sin(i*2.17)+.022*Math.sin(i*4.91))*pow,px=left+w*.5+Math.cos(a)*radius*rough,py=top+h*.5+Math.sin(a)*radius*rough;i?x.lineTo(px,py):x.moveTo(px,py);}x.closePath();x.clip();
        } else if(kind==="CenterCurtain"){
            const visible=w*e;x.beginPath();x.rect(left+(w-visible)*.5,top,visible,h);x.clip();
        } else if(kind==="IrisOpen"){
            x.beginPath();x.arc(left+w*.5,top+h*.5,Math.hypot(w,h)*.56*e,0,Math.PI*2);x.clip();
        } else if(kind==="VenetianShutter"){
            const slats=7,band=h/slats;x.beginPath();for(let i=0;i<slats;i++){const local=clamp((p*1.35-i*.075)/.58),open=band*local,y=top+i*band+(band-open)*.5;x.rect(left,y,w,open);}x.clip();
        }
        x.drawImage(source,left,top,w,h);x.restore();
    }
    const multiply = (target, mask) => { const x = target.getContext("2d"); x.save(); x.globalCompositeOperation = "destination-in"; x.drawImage(mask, 0, 0); x.restore(); };
    const rasterKinds = new Set([...revealEntrances, "Typewriter", "Wave", "Fragments", "TearIn"]);
    function rasterMotion(clips, time) {
        return clips.filter(c => time >= c.start && time < c.start + c.duration && rasterKinds.has(c.options.kind)).at(-1);
    }
    function drawRasterMotion(x, source, clip, time, left = 0, top = 0) {
        const {width: w, height: h} = source, k = clip.options.kind, p = progress(clip, time), strength = power(clip);
        if (k === "Typewriter") {
            x.save(); x.translate(left, top); typewriter(x, source, p); x.restore();
        } else if (k === "Wave") {
            const strip = Math.max(4, Math.floor(w / 80)), amplitude = Math.min(h * .16, Math.max(1, h * .035 * strength));
            const phase = p * Math.PI * 2 * clip.options.speed;
            for (let sx = 0; sx < w; sx += strip) {
                const dw = Math.min(strip, w - sx), y = Math.sin(sx / w * Math.PI * 4 + phase) * amplitude;
                x.drawImage(source, sx, 0, dw, h, left + sx - 1, top + y, dw + 2, h);
            }
        } else if (k === "Fragments") {
            const opacity = x.globalAlpha;
            for (let index = 0; index < 48; index++) {
                const order = (index * 37 + 11) % 48, local = clamp((p - order / 48 * .55) / .45);
                if (!local) continue;
                const sw = w / 8, sh = h / 6, sx = index % 8 * sw, sy = Math.floor(index / 8) * sh;
                const dx = ((order * 17 % 15) - 7) * w * .006 * strength * (1 - local);
                const dy = ((order * 11 % 13) - 6) * h * .01 * strength * (1 - local);
                x.globalAlpha = opacity * local;
                x.drawImage(source, sx, sy, sw, sh, left + sx + dx - 1, top + sy + dy - 1, sw + 2, sh + 2);
            }
            x.globalAlpha = opacity;
        } else if (k === "TearIn") {
            if (!p) return;
            const tooth = Math.min(h * .12, Math.max(2, h * .035 * strength));
            x.save(); x.beginPath(); x.moveTo(left, top);
            for (let i = 0; i <= 18; i++) {
                const jitter = i === 0 || i === 18 ? 0 : Math.sin(i * 13.17 + 1.4) * tooth;
                x.lineTo(left + clamp(p * w + jitter, 0, w), top + h * i / 18);
            }
            x.lineTo(left, top + h); x.closePath(); x.clip(); x.drawImage(source, left, top); x.restore();
        } else {
            drawEntrance(x, source, k, p, strength, left, top);
        }
    }
    function shape(r, b) {
        const p = new Path2D(), { x, y, width: w, height: h } = b;
        if (r.shape === "Ellipse") p.ellipse(x + w / 2, y + h / 2, w / 2, h / 2, 0, 0, Math.PI * 2);
        else if (r.shape === "RoundedRectangle") p.roundRect(x, y, w, h, Math.min(w, h) * .18);
        else if ((r.shape === "Freehand" || r.shape === "Polygon") && r.points.length > 2) {
            r.points.forEach((v, i) => i ? p.lineTo(x + v.x * w, y + v.y * h) : p.moveTo(x + v.x * w, y + v.y * h)); p.closePath();
        } else p.rect(x, y, w, h);
        return p;
    }
    function effective(clips, time) {
        const list = clips.filter(c => c.enabled && !retired.has(c.options.kind)).slice().sort((a, b) => a.start - b.start), chosen = new Map();
        for (const c of list) if (c.sequenceId && (!chosen.has(c.sequenceId) || c.start <= time)) chosen.set(c.sequenceId, c.id);
        return list.filter(c => !c.sequenceId || chosen.get(c.sequenceId) === c.id);
    }
    function progress(c, time) {
        const elapsed = clamp(time - c.start, 0, c.duration) + c.sourceOffset, total = c.sourceDuration ?? c.duration;
        if (elapsed >= total - 1e-10) return 1;
        if (!c.loop) return clamp(elapsed / total);
        const cycle = elapsed / Math.max(.016, c.loopPeriod); return Math.max(0, cycle - Math.floor(cycle + 1e-10));
    }
    function value(m, property, frame) {
        const keys = m?.tracks.find(t => t.property === property)?.keys.slice().sort((a, b) => a.frame - b.frame);
        const def = ["Opacity", "ScaleX", "ScaleY"].includes(property) ? 1 : property.startsWith("Anchor") ? .5 : 0;
        if (!keys?.length) return def;
        if (frame <= keys[0].frame) return keys[0].value;
        for (let i = 1; i < keys.length; i++) if (frame < keys[i].frame) {
            const a = keys[i - 1], b = keys[i]; let t = (frame - a.frame) / (b.frame - a.frame);
            if (a.easing === "EaseIn") t *= t;
            else if (a.easing === "EaseOut") t = 1 - (1 - t) ** 2;
            else if (a.easing === "EaseInOut") t = t * t * (3 - 2 * t);
            else if (a.easing === "Hold") t = 0;
            return a.value + (b.value - a.value) * t;
        }
        return keys.at(-1).value;
    }
    function bannerPopScale(progress) {
        const keys=[[0,1],[7,1.12],[15,.98],[23,1.04],[30,1],[36,1]],frame=clamp(progress)*36;
        for(let i=1;i<keys.length;i++)if(frame<keys[i][0]){const a=keys[i-1],b=keys[i];let t=(frame-a[0])/(b[0]-a[0]);t=t*t*(3-2*t);return a[1]+(b[1]-a[1])*t;}
        return 1;
    }
    function bannerSquash(progress) {
        const x=[[0,1],[5,1.12],[11,.92],[18,1.04],[23,.98],[30,1]],y=[[0,1],[5,.88],[11,1.08],[18,.96],[23,1.02],[30,1]],frame=clamp(progress)*30;
        const sample=keys=>{for(let i=1;i<keys.length;i++)if(frame<keys[i][0]){const a=keys[i-1],b=keys[i];let t=(frame-a[0])/(b[0]-a[0]);t=t*t*(3-2*t);return a[1]+(b[1]-a[1])*t;}return 1;};
        return [sample(x),sample(y)];
    }
    function motion(clips, time, bounds, digitBounce) {
        const s = { alpha: 1, scale: 1, sx: 1, sy: 1, ax: .5, ay: .5, x: 0, y: 0, angle: 0, top:0,bottom:0,left:0,right:0,typewriter:false,reveal:false };
        const first = clips.find(c => entrances.has(c.options.kind) || c.options.kind === "UserMotion" && value(c.motion, "Opacity", 0) === 0);
        const user = clips.filter(c => c.options.kind === "UserMotion" && c.motion && time >= c.start).at(-1);
        if (user) {
            const f = progress(user, time) * user.motion.lengthFrames, m = user.motion;
            s.x = value(m, "X", f) * bounds.width; s.y = value(m, "Y", f) * bounds.height;
            s.sx = value(m, "ScaleX", f); s.sy = value(m, "ScaleY", f); s.angle = value(m, "Rotation", f);
            s.alpha = value(m, "Opacity", f); s.ax = value(m, "AnchorX", f); s.ay = value(m, "AnchorY", f);
            s.top=value(m,"CropTop",f);s.bottom=value(m,"CropBottom",f);s.left=value(m,"CropLeft",f);s.right=value(m,"CropRight",f);
        }
        if (first && time < first.start) s.alpha = 0;
        for (const c of clips) {
            if (time < c.start) continue;
            const p = progress(c, time), k = c.options.kind, pow = power(c), speed = c.options.speed, envelope = Math.sin(Math.PI * p) ** 2;
            if (entrances.has(k)) {
                const q = clamp(p ** (1 / speed)), ease = 1 - (1 - q) ** 3; if(!["WipeRight","WipeFromRight","WipeFromTop","WipeFromBottom","Typewriter","StampImpact","SideTabSlide"].includes(k)&&!revealEntrances.has(k))s.alpha *= ease;
                if(time<c.start+c.duration&&rasterKinds.has(k))s.reveal=true;
                if (k === "RiseIn") s.y += (1 - ease) * bounds.height * (.65 + .4 * pow);
                if (k === "FallIn") s.y -= (1 - ease) * bounds.height * (.65 + .4 * pow);
                if (k === "WipeRight") s.right=Math.max(s.right,1-ease);
                if (k === "WipeFromRight") s.left=Math.max(s.left,1-ease);
                if (k === "WipeFromTop") s.bottom=Math.max(s.bottom,1-ease);
                if (k === "WipeFromBottom") s.top=Math.max(s.top,1-ease);
                if (k === "Typewriter" && time < c.start + c.duration) s.typewriter=true;
                if (k === "ZoomIn") s.scale *= .12 + .88 * ease;
                if (k === "ZoomOutIn") s.scale *= 1 + (1 - ease) * (.4 + .45 * pow);
                if (k === "StampImpact") {
                    if (q < .38) { const t = q / .38, slam = t * t * t; s.scale *= 1 + (.75 + .35 * pow) * (1 - slam); s.angle += -9 * (1 - slam); s.alpha *= clamp(t * 2.2); }
                    else { const settle = (q - .38) / .62, damp = Math.exp(-6 * settle); s.scale *= 1 - .08 * pow * Math.sin(settle * Math.PI * 3) * damp; s.x += Math.sin(settle * Math.PI * 10) * bounds.width * .018 * pow * damp; s.y += Math.cos(settle * Math.PI * 8) * bounds.height * .025 * pow * damp; }
                }
                if (k === "SideTabSlide") {
                    const c1 = 1.70158, c3 = c1 + 1, backOut = 1 + c3 * (q - 1) ** 3 + c1 * (q - 1) ** 2;
                    s.x -= (1 - backOut) * bounds.width * (.9 + .25 * pow); s.alpha *= clamp(q * 2.5);
                }
            } else if (time < c.start + c.duration) {
                if (k === "Zoom") s.scale *= 1 + .23 * pow * Math.sin(p * Math.PI * speed) ** 2;
                if (k === "HeartbeatPulse") {
                    const cyc = (p * speed) % 1;
                    const beat = cyc < .22 ? .11 * Math.sin(cyc / .22 * Math.PI) : cyc >= .26 && cyc < .52 ? .17 * Math.sin((cyc - .26) / .26 * Math.PI) : 0;
                    s.scale *= 1 + beat * pow;
                }
                if (k === "PopReturn") { const pop=1+(bannerPopScale((p*speed)%1)-1)*pow; s.sx*=pop; s.sy*=pop; }
                if (k === "Squash") { const [sx,sy]=bannerSquash((p*speed)%1); s.sx*=1+(sx-1)*pow; s.sy*=1+(sy-1)*pow; }
                if (k === "Wave") s.reveal=true;
                if (k === "Blink") s.alpha*=.12+.88*(.5+.5*Math.cos(p*speed*Math.PI*4));
                if (k === "Bounce" && !digitBounce) s.y -= Math.abs(Math.sin(p * Math.PI * 3 * speed)) * bounds.height * .32 * pow * envelope;
                if (k === "Shake") { s.angle += Math.sin(p * Math.PI * 14 * speed) * 8 * pow * envelope; s.x += Math.sin(p * Math.PI * 20 * speed) * bounds.width * .035 * pow * envelope; }
                if (k === "Float") { s.y -= Math.sin(p * Math.PI * 2 * speed) * bounds.height * .22 * pow * envelope; s.angle += Math.sin(p * Math.PI * 2 * speed) * 2 * pow * envelope; }
            }
        }
        return s;
    }
    const identity = s => s.alpha === 1 && s.scale === 1 && s.sx === 1 && s.sy === 1 && s.x === 0 && s.y === 0 && s.angle === 0 && !s.top&&!s.bottom&&!s.left&&!s.right&&!s.typewriter&&!s.reveal;
    function crop(x,b,s){if(s.top||s.bottom||s.left||s.right){x.beginPath();x.rect(b.x+b.width*s.left,b.y+b.height*s.top,Math.max(0,b.width*(1-s.left-s.right)),Math.max(0,b.height*(1-s.top-s.bottom)));x.clip();}}
    function transform(x, b, s) {
        const ax = b.x + b.width * s.ax, ay = b.y + b.height * s.ay;
        x.translate(ax + s.x, ay + s.y); x.rotate(s.angle * Math.PI / 180); x.scale(s.scale * s.sx, s.scale * s.sy); x.translate(-ax, -ay);
    }
    const local = a => ({ x: 0, y: 0, width: a.width, height: a.height });
    function maskCoverage(r, parent, time, key) {
        const active = r.masks.filter(m => m.enabled && !(m.startAtInPoint && time < m.start) && !(time >= m.start + m.duration && m.endMode === "Release"));
        const result = blank(key, parent.width, parent.height), x = result.getContext("2d");
        if (!active.length || active[0].operation !== "Add") { x.fillStyle = "white"; x.fillRect(0, 0, result.width, result.height); }
        for (const m of active) {
            const one = blank(key + "-one", parent.width, parent.height), c = one.getContext("2d");
            if (time >= m.start && !(time >= m.start + m.duration && m.endMode === "Zero")) {
                const f = clamp((time - m.start) / m.duration) * (m.motion?.lengthFrames ?? 1), b = { x: m.bounds.x * data.width - parent.x, y: m.bounds.y * data.height - parent.y, width: m.bounds.width * data.width, height: m.bounds.height * data.height };
                const s = { x: value(m.motion, "X", f) * b.width, y: value(m.motion, "Y", f) * b.height, angle: value(m.motion, "Rotation", f), scale: 1, sx: value(m.motion, "ScaleX", f), sy: value(m.motion, "ScaleY", f), ax: value(m.motion, "AnchorX", f), ay: value(m.motion, "AnchorY", f) };
                s.top=value(m.motion,"CropTop",f);s.bottom=value(m.motion,"CropBottom",f);s.left=value(m.motion,"CropLeft",f);s.right=value(m.motion,"CropRight",f);c.save(); transform(c, b, s);crop(c,b,s); c.drawImage(image(assets.get(r.id).masks.find(a => a.id === m.id).image), 0, 0); c.restore();
                if (m.invert) { const old = copy(key + "-invert", one); c.fillStyle = "white"; c.fillRect(0, 0, one.width, one.height); c.globalCompositeOperation = "destination-out"; c.drawImage(old, 0, 0); c.globalCompositeOperation = "source-over"; }
                c.globalCompositeOperation = "destination-in"; c.globalAlpha = clamp(m.opacity * value(m.motion, "Opacity", f)); c.fillStyle = "white"; c.fillRect(0, 0, one.width, one.height); c.globalAlpha = 1;
            }
            x.globalCompositeOperation = m.operation === "Subtract" ? "destination-out" : m.operation === "Intersect" ? "destination-in" : "source-over"; x.drawImage(one, 0, 0);
        }
        x.globalCompositeOperation = "source-over"; return result;
    }
    function drawRoute(x,r,w,h,clip,p,opacity){
        const route=clip.route,compiled=assets.get(r.id).routes?.find(a=>a.id===clip.id);if(!route||!compiled)return;
        const points=route.points,segments=compiled.segments,duration=points.reduce((s,v,i)=>s+v.stop+(i?v.move:0),0),seconds=clamp(p)*duration;
        let sample={x:points[0].x,y:points[0].y,angle:segments.length?Math.atan2(segments[0].y[1]-points[0].y,segments[0].x[1]-points[0].x):0,distance:0,point:0,stopped:true,icon:points[0].icon??route.icon},completed=0,icon=sample.icon;
        if(seconds>=points[0].stop)for(let i=0;i<segments.length;i++){
            const s=segments[i],point=points[i+1];icon=points[i].icon??icon;
            if(seconds<s.start+s.duration){const f=clamp((seconds-s.start)/s.duration),d=f*s.length;let j=1;while(j<s.distance.length-1&&s.distance[j]<d)j++;const mix=(d-s.distance[j-1])/Math.max(1e-12,s.distance[j]-s.distance[j-1]);sample={x:s.x[j-1]+(s.x[j]-s.x[j-1])*mix,y:s.y[j-1]+(s.y[j]-s.y[j-1])*mix,angle:Math.atan2(s.y[j]-s.y[j-1],s.x[j]-s.x[j-1]),distance:completed+d,point:i,stopped:false,icon};break;}
            completed+=s.length;if(seconds<s.start+s.duration+point.stop||i===segments.length-1){sample={x:point.x,y:point.y,angle:Math.atan2(s.y.at(-1)-s.y.at(-2),s.x.at(-1)-s.x.at(-2)),distance:completed,point:i+1,stopped:true,icon:point.icon??icon};break;}
        }
        const full=new Path2D(),past=new Path2D();let used=0;
        for(const s of segments){full.moveTo(s.x[0]*w,s.y[0]*h);past.moveTo(s.x[0]*w,s.y[0]*h);for(let j=1;j<s.x.length;j++){full.lineTo(s.x[j]*w,s.y[j]*h);if(used+s.distance[j]<=sample.distance)past.lineTo(s.x[j]*w,s.y[j]*h);else if(used+s.distance[j-1]<sample.distance)past.lineTo(sample.x*w,sample.y*h);}used+=s.length;}
        x.save();x.lineCap='round';x.lineJoin='round';x.lineWidth=route.lineWidth;x.globalAlpha=route.opacity*opacity;
        if(route.futurePath){x.strokeStyle=compiled.color;x.globalAlpha*=60/255;x.stroke(full);x.globalAlpha=route.opacity*opacity;}
        if(route.outline>0){x.strokeStyle=compiled.outlineColor;x.lineWidth=route.lineWidth+route.outline*2;x.stroke(past);}x.lineWidth=route.lineWidth;x.strokeStyle=compiled.color;
        if(route.lineStyle==='Dashed')x.setLineDash([12,8]);else if(route.lineStyle==='Dotted')x.setLineDash([1,route.lineWidth*2]);x.stroke(past);x.setLineDash([]);
        if(route.lineStyle==='Arrows'){used=0;for(const s of segments){for(let j=8;j<s.x.length;j+=16){if(used+s.distance[j]>sample.distance)continue;x.save();x.translate(s.x[j]*w,s.y[j]*h);x.rotate(Math.atan2((s.y[j]-s.y[j-1])*h,(s.x[j]-s.x[j-1])*w));x.beginPath();x.moveTo(-7,-5);x.lineTo(0,0);x.lineTo(-7,5);x.stroke();x.restore();}used+=s.length;}}
        const stopStart=sample.point===0?0:segments[sample.point-1].start+segments[sample.point-1].duration;
        if(route.arrival&&sample.stopped&&points[sample.point].stop>0&&seconds>=stopStart&&seconds<stopStart+points[sample.point].stop){x.globalAlpha=200/255*route.opacity*opacity;x.lineWidth=2;x.beginPath();x.arc(sample.x*w,sample.y*h,route.iconSize*.65,0,Math.PI*2);x.stroke();}
        x.globalAlpha=opacity;x.translate(sample.x*w,sample.y*h);const angle=Math.atan2(Math.sin(sample.angle)*h,Math.cos(sample.angle)*w),left=Math.cos(angle)<-1e-9;let rotation=0,flip=false;if(route.direction==='Horizontal')flip=left;else if(route.direction==='Follow'){rotation=angle;if(left&&Math.abs(Math.cos(angle))>=Math.abs(Math.sin(angle))-1e-9){rotation+=angle>0?-Math.PI:Math.PI;flip=true;}}x.rotate(rotation);if(flip)x.scale(-1,1);
        if(route.animate&&!sample.stopped){x.translate(0,Math.sin(p*duration*8)*2);x.rotate(Math.sin(p*duration*6)*3*Math.PI/180);}const sprite=image(compiled.icons[sample.icon]);const scale=Math.min(route.iconSize/sprite.width,route.iconSize/sprite.height);x.drawImage(sprite,-sprite.width*scale/2,-sprite.height*scale/2,sprite.width*scale,sprite.height*scale);x.restore();
    }
    function decoration(x, r, w, h, c, p, opacity, alpha = null) {
        if(c.options.kind==='TravelRoute'){drawRoute(x,r,w,h,c,p,opacity);return;}alpha??=image(assets.get(r.id).image);
        const pow = power(c), edge = clamp(Math.min(p, 1 - p) * 9), amplitude = Math.min(1, .65 * pow) * opacity * edge;
        const outline = shape(r, { x: 0, y: 0, width: w, height: h }), k = c.options.kind;
        x.save(); x.lineCap = "butt";
        if (k === "Sweep") {
            const surface=blank(r.id+"-sweep",Math.ceil(w),Math.ceil(h)), d=surface.getContext("2d");d.save();d.clip(outline,"evenodd");const at=(-.4+1.8*p)*w,g=d.createLinearGradient(at-w*.14,0,at+w*.14,h);
            g.addColorStop(0,tint(c,255,255,255,0));g.addColorStop(.5,tint(c,255,255,255,245/255*amplitude));g.addColorStop(1,tint(c,255,255,255,0));d.fillStyle=g;d.fillRect(0,0,w,h);d.restore();if(alpha)multiply(surface,alpha);x.drawImage(surface,0,0,w,h);
        } else if (k === "Glow") {
            x.strokeStyle = tint(c,255,218,88,240/255*amplitude); x.lineWidth = Math.max(3, h * .07 * pow);
            x.filter = `blur(${Math.max(3, h * .15 * pow)}px)`; x.stroke(outline); x.filter = "none"; x.lineWidth = Math.max(2, h * .025); x.stroke(outline);
        } else if(k === "DrawCircle") {
            x.strokeStyle=tint(c,255,88,98,opacity);x.lineWidth=Math.max(2,h*.035*pow);x.lineCap='round';x.beginPath();x.ellipse(w/2,h/2,w*.54,h*.58,0,-Math.PI/2,-Math.PI/2+p*Math.PI*2);x.stroke();
        } else if (k === "StrikeThrough") {
            x.strokeStyle=tint(c,255,68,82,opacity); x.lineWidth=Math.max(2,h*.055*pow); x.lineCap="round";
            x.beginPath(); x.moveTo(0,h*.54); x.lineTo(w*p,h*.54); x.stroke();
        } else if (k === "Halftone") {
            x.clip(outline,"evenodd"); x.fillStyle=tint(c,255,231,89,210/255*amplitude);
            const spacing=clamp(h/8,5,24), radius=Math.max(1,spacing*.23*pow*edge);
            for(let y=spacing/2;y<h;y+=spacing)for(let sx=spacing/2;sx<w;sx+=spacing){
                x.beginPath(); x.arc(sx,y,radius,0,Math.PI*2); x.fill();
            }
        } else if (k === "ColorSplit") {
            const offset=Math.max(2,w*.012*pow);
            if(alpha){
                x.save(); x.clip(outline,"evenodd");
                for(const [shift,red,green,blue] of [[-offset,255,30,112],[offset,22,235,255]]){
                    const layer=blank(r.id+"-color-split",Math.ceil(w),Math.ceil(h)), surface=layer.getContext("2d");
                    surface.fillStyle=tint(c,red,green,blue,150/255*amplitude); surface.fillRect(0,0,w,h);
                    multiply(layer,alpha); x.drawImage(layer,shift,0);
                }
                x.restore();
            }
            x.strokeStyle=tint(c,255,255,255,100/255*amplitude); x.lineWidth=Math.max(1,h*.012);
            for(let band=0;band<5;band++){
                const y=(.18+band*.16)*h+Math.sin(p*18+band)*h*.025;
                x.beginPath(); x.moveTo(w*.06,y); x.lineTo(w*(.3+.12*(band%3)),y); x.stroke();
            }
        } else if (k === "PaperCorner") {
            const fold=Math.max(3,Math.min(w,h)*.32*pow*(.25+.75*p));
            x.beginPath(); x.moveTo(w,0); x.lineTo(w-fold,0); x.lineTo(w,fold); x.closePath();
            x.fillStyle=tint(c,20,30,44,150/255*opacity); x.fill();
            x.fillStyle=tint(c,244,247,248,230/255*opacity); x.fill();
            x.strokeStyle=tint(c,125,138,145,190/255*opacity); x.lineWidth=Math.max(1,h*.012);
            x.beginPath(); x.moveTo(w-fold,0); x.lineTo(w,fold); x.stroke();
        } else if (k === "Border") {
            const g = x.createConicGradient(p * Math.PI * 2, w / 2, h / 2); g.addColorStop(0, tint(c,255,211,67,amplitude)); g.addColorStop(.3, tint(c,255,255,255,amplitude)); g.addColorStop(1, tint(c,255,211,67,.117647)); x.strokeStyle = g; x.lineWidth = Math.max(3, h * .065 * pow); x.stroke(outline);
        } else if (k === "Ripple") {
            x.strokeStyle = tint(c,255,225,120,240/255*(1-p)*amplitude); x.lineWidth = Math.max(4, Math.min(w, h) * .10 * pow);
            x.beginPath(); x.arc(w / 2, h / 2, Math.hypot(w, h) * .5 + p * Math.min(w, h) * .65 * pow, 0, Math.PI * 2); x.stroke();
        } else if (k === "Rays") {
            x.lineWidth = Math.max(2, h * .04 * pow); x.lineCap = "round"; x.strokeStyle = tint(c,255,229,99,amplitude);
            for (let i = 0; i < 12; i++) { const a = i * Math.PI / 6, spread = .15 + p * .45 * pow, px = w / 2 + Math.cos(a) * w * (.5 + spread), py = h / 2 + Math.sin(a) * h * (.5 + spread); x.beginPath(); x.moveTo(px, py); x.lineTo(px + Math.cos(a) * h * .35 * pow, py + Math.sin(a) * h * .35 * pow); x.stroke(); }
        } else if (k === "OrbitBurst") {
            for (let i = 0; i < 10; i++) { const a = i * Math.PI / 5 + p * Math.PI * 2 * c.options.speed, radius = .45 + p * .7 * pow; x.fillStyle = i % 2 ? tint(c,112,243,222,240/255*amplitude) : tint(c,255,230,78,240/255*amplitude); x.beginPath(); x.arc(w / 2 + Math.cos(a) * w * radius, h / 2 + Math.sin(a) * h * radius, Math.max(2, h * .085 * pow * (1 - p * .6)), 0, Math.PI * 2); x.fill(); }
        } else if (k === "Pollen") {
            x.save();x.clip(outline,"evenodd");
            for(let i=0;i<18;i++){const seed=i*2.3999632,drift=(p*1.4+i*.173)%1,px=(.08+((i*37)%83)/100+Math.sin(seed+p*4)*.035)*w,py=(1-drift)*h+Math.sin(seed+p*7)*h*.035,r=Math.max(1.5,h*(.012+(i%4)*.003)*pow);x.fillStyle=tint(c,255,207,76,(i%3===0?220:205)/255*opacity);x.beginPath();x.arc(px,py,r,0,Math.PI*2);x.fill();}
            x.restore();
        } else if (k === "Steam") {
            x.save();x.clip(outline,"evenodd");x.lineCap="round";
            for(let i=0;i<4;i++){const base=w*(.2+i*.2),phase=p*2.4+i*1.7,lift=((p*1.3+i*.19)%1)*h*.32;x.beginPath();x.moveTo(base,h);x.bezierCurveTo(base-w*.09,h*.72-lift,base+w*.09,h*.44-lift,base+Math.sin(phase)*w*.06,h*.14-lift);x.strokeStyle=tint(c,245,249,255,.145*opacity*(.45+.55*Math.sin(p*Math.PI+i)**2));x.lineWidth=Math.max(2,h*.035*pow);x.filter=`blur(${Math.max(1,h*.025)}px)`;x.stroke();}
            x.filter="none";x.restore();
        } else if (k === "StampImpact") {
            const q=clamp(p**(1/c.options.speed));
            if(q>=.34&&q<.92){const ring=(q-.34)/.58,pad=ring*Math.min(w,h)*.26*pow,rad=Math.min(w,h)*.16+pad*.5;x.strokeStyle=tint(c,255,225,110,220/255*(1-ring)*opacity);x.lineWidth=Math.max(2,Math.min(w,h)*.055*pow*(1-ring*.5));x.beginPath();x.roundRect(-pad,-pad,w+pad*2,h+pad*2,rad);x.stroke();}
        } else if (k === "HeartbeatPulse") {
            const cyc=(p*c.options.speed)%1,beat=cyc<.22?Math.sin(cyc/.22*Math.PI):cyc>=.26&&cyc<.52?Math.sin((cyc-.26)/.26*Math.PI):0;
            if(beat>.01){x.strokeStyle=tint(c,255,95,122,200/255*beat*opacity);x.lineWidth=Math.max(2.5,h*.055*pow);x.filter=`blur(${Math.max(2,h*.09*pow)}px)`;x.stroke(outline);x.filter="none";}
        } else if (k === "MarkerSwipe") {
            const ease=1-(1-p)**3,topY=h*(.62-.08*clamp(pow-1,0,1.5)),barH=Math.max(4,h*.34*clamp(.7+.3*pow,.5,1.3)),fillW=w*ease,slant=Math.min(w*.06,barH*.35);
            x.fillStyle=tint(c,255,232,64,135/255*opacity);x.beginPath();x.moveTo(0,topY+barH);x.lineTo(slant,topY);x.lineTo(Math.max(slant,fillW),topY);x.lineTo(Math.max(0,fillW-slant),topY+barH);x.closePath();x.fill();
        } else if (k === "NeonBorderChase") {
            const phase=(p*c.options.speed)%1,strokeW=Math.max(2.5,Math.min(w,h)*.055*pow),segs=22,tail=.24;
            x.lineCap="round";x.lineJoin="round";
            for(let comet=0;comet<2;comet++){
                const head=(phase+comet*.5)%1;
                for(let s=0;s<segs;s++){const f0=s/segs,f1=(s+1)/segs,a0=perimeterPoint(r,w,h,(head-tail*(1-f0)+1)%1),a1=perimeterPoint(r,w,h,(head-tail*(1-f1)+1)%1);x.lineWidth=strokeW*(.35+.65*f1);x.strokeStyle=tint(c,96,245,255,245/255*f1*f1*opacity);x.beginPath();x.moveTo(a0[0],a0[1]);x.lineTo(a1[0],a1[1]);x.stroke();}
                const tip=perimeterPoint(r,w,h,head);x.fillStyle=`rgba(255,255,255,${clamp(245/255*opacity)})`;x.beginPath();x.arc(tip[0],tip[1],strokeW*.65,0,Math.PI*2);x.fill();
            }
        } else if (k === "UrgencyGauge") {
            const ease=1-(1-p)**2.4,minH=Math.min(4,h),barH=clamp(h*.15*pow,minH,Math.max(minH,h*.36)),barY=h-barH,rad=barH*.5,fillW=Math.max(barH,w*ease);
            x.fillStyle=`rgba(15,25,36,${clamp(175/255*opacity)})`;x.beginPath();x.roundRect(0,barY,w,barH,rad);x.fill();
            const g=x.createLinearGradient(0,barY,w,barY);g.addColorStop(0,`rgba(255,200,87,${clamp(245/255*opacity)})`);g.addColorStop(1,tint(c,255,86,108,250/255*opacity));
            x.fillStyle=g;x.beginPath();x.roundRect(0,barY,Math.min(w,fillW),barH,rad);x.fill();
            if(p<.98){x.fillStyle=`rgba(255,255,255,${clamp(240/255*opacity)})`;x.beginPath();x.arc(Math.max(rad,Math.min(w-rad,fillW)),barY+rad,rad*.75,0,Math.PI*2);x.fill();}
        } else if (k === "StarTwinkle") {
            const stars=[[.12,.22],[.88,.20],[.50,.14],[.20,.80],[.84,.78]],maxR=Math.max(5,Math.min(w,h)*.19*pow);
            for(let i=0;i<stars.length;i++){
                const local=(p*c.options.speed*1.4+i*.23)%1;let bloom=Math.sin(local*Math.PI);bloom*=bloom;if(bloom<.04)continue;
                const sx=stars[i][0]*w,sy=stars[i][1]*h,rad=maxR*(.35+.65*bloom),inner=rad*.22;
                x.save();x.translate(sx,sy);x.rotate(local*45*Math.PI/180);x.beginPath();
                for(let j=0;j<8;j++){const ang=j*Math.PI/4,rr=j%2===0?rad:inner,px=Math.cos(ang)*rr,py=Math.sin(ang)*rr;j?x.lineTo(px,py):x.moveTo(px,py);}
                x.closePath();x.fillStyle=tint(c,255,246,196,235/255*bloom*opacity);x.fill();
                x.fillStyle=`rgba(255,255,255,${clamp(250/255*bloom*opacity)})`;x.beginPath();x.arc(0,0,inner*.9,0,Math.PI*2);x.fill();x.restore();
            }
        }
        x.restore();
    }
    function perimeterPoint(r,w,h,t){
        t=((t%1)+1)%1;
        if(r.shape==="Ellipse"){const a=t*Math.PI*2-Math.PI*.5;return [w*.5+Math.cos(a)*w*.5,h*.5+Math.sin(a)*h*.5];}
        let d=t*2*(w+h);
        if(d<=w)return [d,0];d-=w;
        if(d<=h)return [w,d];d-=h;
        if(d<=w)return [w-d,h];d-=w;
        return [0,h-d];
    }
    function tint(c,r,g,b,a){const s=c.options.color;if(s){const hex=s.replace('#','');if(hex.length===8){a*=parseInt(hex.slice(0,2),16)/255;r=parseInt(hex.slice(2,4),16);g=parseInt(hex.slice(4,6),16);b=parseInt(hex.slice(6,8),16);}else if(hex.length===6){r=parseInt(hex.slice(0,2),16);g=parseInt(hex.slice(2,4),16);b=parseInt(hex.slice(4,6),16);}}return `rgba(${r},${g},${b},${clamp(a)})`;}
    function digits(x, r, a, clips, time, prepared = null) {
        const roll = clips.filter(c => c.options.kind === "DigitRoll" && time >= c.start && time < c.start + c.duration).at(-1);
        const bounce = clips.filter(c => c.options.kind === "Bounce" && time >= c.start && time < c.start + c.duration).at(-1);
        if ((!roll && !bounce) || !a.digits.length) return false;
        const foreground = prepared?.image ?? image(a.image), backing = prepared?.backing ?? image(a.backing);
        x.save(); if (roll) x.clip(shape(r, local(a)), "evenodd"); if (!a.digitErase) x.drawImage(backing, 0, 0); x.fillStyle = a.ink; x.textAlign = "left"; x.textBaseline = "alphabetic";
        a.digits.forEach((cell, i) => {
            const p = bounce ? progress(bounce, time) : 0, delayed = clamp((p - i / a.digits.length * .35) / .65), offset = bounce ? -Math.sin(delayed * Math.PI) * cell.height * .75 * power(bounce) : 0;
            const y = cell.y + offset;
            if (!roll || progress(roll, time) >= .5 + .48 * (i + 1) / a.digits.length) x.drawImage(foreground, cell.x, cell.y, cell.width, cell.height, cell.x, y, cell.width, cell.height);
            else {
                const turns = (1 - (1 - progress(roll, time)) ** 2) * 45 * roll.options.speed, tick = Math.floor(turns), number = (((data.seeds[roll.id] + i * 17 + tick * 71) >>> 0) % 10), shift = (turns - tick) * cell.height;
                const slot=a.rollSlots?.[i]??cell;x.save();x.beginPath();x.rect(slot.x,slot.y+offset,slot.width,slot.height);x.clip();
                for (let row = -1; row <= 0; row++) {
                    const value=(number-row+10)%10,glyph=a.rollGlyphs?.[i];
                    if(glyph){x.drawImage(image(glyph.image),0,value*glyph.height,glyph.width,glyph.height,glyph.x,glyph.y+offset+shift+row*cell.height,glyph.width,glyph.height);continue;}
                    const text=String(value);x.font=`bold ${slot.fontSizes?.[value]??cell.height/.74}px Arial`;const metrics=x.measureText(text); const baseline = (metrics.actualBoundingBoxAscent - metrics.actualBoundingBoxDescent) / 2,center=(metrics.actualBoundingBoxRight-metrics.actualBoundingBoxLeft)/2; x.fillText(text, cell.x + cell.width / 2-center, y + cell.height / 2 + baseline + shift + row * cell.height);
                }
                x.restore();
            }
        }); x.restore(); return true;
    }
    function applyArea(frame, r, parent, time, clips) {
        const a = assets.get(r.id); if (!clips.length) return;
        if(a.customRaster||r.softness?.enabled||r.contentOnly){applySoftArea(frame,r,parent,time,a,clips);return;}
        const b = { x: r.bounds.x * data.width - parent.x, y: r.bounds.y * data.height - parent.y, width: r.bounds.width * data.width, height: r.bounds.height * data.height };
        const numeric = a.digits.length > 0 && clips.some(c => ["DigitRoll", "Bounce"].includes(c.options.kind) && time >= c.start && time < c.start + c.duration), s = motion(clips, time, b, numeric);
        const special=rasterMotion(clips,time);
        const masks = maskCoverage(r, parent, time, r.id + "-masks");
        if (!identity(s) || numeric) {
            const old = copy(r.id + "-old", frame), effect = blank(r.id + "-effect", frame.width, frame.height), e = effect.getContext("2d");
            e.fillStyle = a.background; e.fillRect(0, 0, frame.width, frame.height);
            if (numeric) {
                // Sample the current parent, preserving earlier overlapping local effects.
                const ox = a.x - parent.x, oy = a.y - parent.y;
                const fg = blank(r.id + "-numeric-source", a.width, a.height), n = fg.getContext("2d");
                n.drawImage(old, ox, oy, a.width, a.height, 0, 0, a.width, a.height); multiply(fg, image(a.shape));
                const backing = copy(r.id + "-numeric-backing", fg), bk = backing.getContext("2d"); bk.save(); bk.clip(shape(r, local(a)), "evenodd"); bk.fillStyle = a.background; for (const cell of a.digits) { bk.clearRect(cell.x, cell.y, cell.width, cell.height); bk.fillRect(cell.x, cell.y, cell.width, cell.height); } bk.restore();
                e.clearRect(0, 0, effect.width, effect.height); e.drawImage(old, 0, 0); e.globalCompositeOperation = "destination-out"; e.drawImage(image(a.erase), ox, oy); e.globalCompositeOperation = "source-over"; e.drawImage(image(a.fill), ox, oy);
                e.save(); e.translate(ox, oy); transform(e, local(a), s);crop(e,local(a),s); e.globalAlpha = clamp(s.alpha); digits(e, r, a, clips, time, { image: fg, backing }); e.globalAlpha = 1;
                for (const c of clips) if (time >= c.start && (time < c.start + c.duration || holds(c.options.kind))) decoration(e, r, a.width, a.height, c, progress(c, time), s.alpha); e.restore();
            } else { e.save(); transform(e, b, s);crop(e,b,s); e.globalAlpha = clamp(s.alpha);if(special)drawRasterMotion(e,image(a.image),special,time,a.x-parent.x,a.y-parent.y);else e.drawImage(old, 0, 0); e.restore(); }
            const coverage = blank(r.id + "-coverage", frame.width, frame.height), c = coverage.getContext("2d"); c.fillStyle = "white";
            if (numeric) c.fillRect(0, 0, coverage.width, coverage.height);
            else { c.fill(shape(r, b), "evenodd"); c.save(); transform(c, b, s); c.fill(shape(r, b), "evenodd"); c.restore(); }
            multiply(coverage, masks); multiply(effect, coverage);
            const x = frame.getContext("2d"); x.globalCompositeOperation = "destination-out"; x.drawImage(coverage, 0, 0); x.globalCompositeOperation = "lighter"; x.drawImage(effect, 0, 0); x.globalCompositeOperation = "source-over";
        }
        if (numeric) return;
        const decor = blank(r.id + "-decor", frame.width, frame.height), d = decor.getContext("2d"); d.save(); transform(d, b, s);crop(d,b,s); d.translate(b.x, b.y);
        for (const c of clips) if (time >= c.start && (time < c.start + c.duration || holds(c.options.kind))) decoration(d, r, b.width, b.height, c, progress(c, time), s.alpha);
        d.restore(); multiply(decor, masks); frame.getContext("2d").drawImage(decor, 0, 0);
    }
    function numericAt(a, clips, time) {
        return a.digits.length > 0 && clips.some(c => ["DigitRoll", "Bounce"].includes(c.options.kind) && time >= c.start && time < c.start+c.duration);
    }
    function replaceSource(x, a, left, top, numeric) {
        x.save(); x.globalCompositeOperation = "destination-out";
        x.drawImage(image((numeric && a.digitErase) || a.erase), left, top);
        x.globalCompositeOperation = "source-over";
        x.drawImage(image((numeric && a.digitFill) || a.fill), left, top);
        x.restore();
    }
    function applySoftArea(frame,r,parent,time,a,clips){
        if(r.overlayOnly){const layer=blank(r.id+'-overlay-only',parent.width,parent.height),c=layer.getContext('2d');c.translate(a.x-parent.x,a.y-parent.y);for(const clip of clips)if(time>=clip.start&&(time<clip.start+clip.duration||holds(clip.options.kind)))decoration(c,r,a.width,a.height,clip,progress(clip,time),1);multiply(layer,maskCoverage(r,parent,time,r.id+'-overlay-masks'));frame.getContext('2d').drawImage(layer,0,0);return;}
        const b={x:a.x-parent.x,y:a.y-parent.y,width:a.width,height:a.height},s=motion(clips,time,b,a.digits.length>0);
        if(identity(s)&&!clips.some(c=>time>=c.start&&(time<c.start+c.duration||holds(c.options.kind))))return;
        const composed=blank(r.id+"-soft-work",frame.width,frame.height),c=composed.getContext("2d");c.drawImage(frame,0,0);
        if (numericAt(a, clips, time) || !identity(s)) replaceSource(c, a, b.x, b.y, numericAt(a, clips, time));
        const special=rasterMotion(clips,time);
        c.save();transform(c,b,s);crop(c,b,s);c.globalAlpha=clamp(s.alpha);const number=blank(r.id+"-soft-number",a.width,a.height);if(digits(number.getContext("2d"),r,a,clips,time))c.drawImage(number,b.x,b.y);else if(special)drawRasterMotion(c,image(a.image),special,time,b.x,b.y);else if(!identity(s)) c.drawImage(image(a.image),b.x,b.y);c.globalAlpha=1;c.translate(b.x,b.y);
        for(const clip of clips)if(time>=clip.start&&(time<clip.start+clip.duration||holds(clip.options.kind)))decoration(c,r,b.width,b.height,clip,progress(clip,time),s.alpha);
        c.restore();const masks=maskCoverage(r,parent,time,r.id+"-masks");multiply(composed,masks);
        const f=frame.getContext("2d");f.globalCompositeOperation="destination-out";f.drawImage(masks,0,0);f.globalCompositeOperation="lighter";f.drawImage(composed,0,0);f.globalCompositeOperation="source-over";
    }
    let sourceCoverage = null;
    function prepareSourceCoverage() {
        const coverage = document.createElement("canvas");
        coverage.width = canvas.width;
        coverage.height = canvas.height;
        const paint = coverage.getContext("2d", { willReadFrequently: true });
        paint.drawImage(image(data.source), 0, 0);
        const pixels = paint.getImageData(0, 0, coverage.width, coverage.height);
        const bytes = pixels.data;
        let hasClearPixels = false;
        for (let i = 3; i < bytes.length; i += 4) {
            if (bytes[i] === 0) hasClearPixels = true;
            else bytes[i] = 255;
        }
        if (!hasClearPixels) return;
        paint.putImageData(pixels, 0, 0);
        sourceCoverage = coverage;
    }
    function render(time,rest=false,holdOriginalPrice=false) {
        if (background && !timelineBeforeFocus && focusIndex === cleanFocus && focusProgress(performance.now()) >= 1 &&
            manualTime === null && manualElapsed === null) {
            ctx.clearRect(0,0,canvas.width,canvas.height);
            ctx.drawImage(image(data.source),0,0);
            return;
        }
        if(rest&&plan.restMode!=="Hold"){
            ctx.clearRect(0,0,canvas.width,canvas.height);
            if(plan.restMode!=="Transparent" || (background && focusStarted)){ctx.drawImage(image(data.source),0,0);drawBlurFocus();}
            return;
        }
        ctx.resetTransform(); ctx.globalAlpha = 1; ctx.globalCompositeOperation = "source-over"; ctx.clearRect(0, 0, canvas.width, canvas.height);
        ctx.drawImage(image(data.source), 0, 0);
        const clipsFor = r => effective(holdOriginalPrice
            ? r.clips.filter(clip => clip.options.kind !== "DigitRoll")
            : r.clips, time);
        const roots = data.regions.filter(r => !r.parentId);
        const visible = r => r.enabled && (!r.parentId || data.regions.find(p => p.id === r.parentId)?.enabled);
        const plain = roots.every(r => r.enabled) && data.regions.filter(visible).every(r => {
            if (r.masks.some(m => m.enabled)) return false;
            const a = assets.get(r.id), clips = clipsFor(r), state = motion(clips, time, a, a.digits.length > 0);
            return identity(state) && !clips.some(c => time >= c.start && time < c.start+c.duration && ["DigitRoll", "Bounce"].includes(c.options.kind));
        });
        if(plain)for(const r of data.regions.filter(visible).slice().reverse()){const a=assets.get(r.id);ctx.save();ctx.translate(a.x,a.y);for(const c of clipsFor(r))if(time>=c.start&&(time<c.start+c.duration||holds(c.options.kind)))decoration(ctx,r,a.width,a.height,c,progress(c,time),1);ctx.restore();}
        if (!plain) {
            const needsRaster = r => {
                const a=assets.get(r.id), clips=clipsFor(r);
                return r.masks.some(m=>m.enabled)||numericAt(a,clips,time)||!identity(motion(clips,time,a,a.digits.length>0))||
                    r.role==="Group"&&data.regions.some(child=>child.parentId===r.id&&child.enabled&&
                        (needsRaster(child)||clipsFor(child).some(c=>time>=c.start&&(time<c.start+c.duration||holds(c.options.kind)))));
            };
            const rasterRoots=new Set(roots.filter(r=>!r.enabled||needsRaster(r)).map(r=>r.id));
            for (const r of roots) {
                if (!rasterRoots.has(r.id) || r.overlayOnly || r.enabled && r.background === "KeepOriginal") continue;
                const a = assets.get(r.id); replaceSource(ctx,a,a.x,a.y,r.enabled&&numericAt(a,clipsFor(r),time));
            }
            for (const r of roots.slice().reverse()) {
                if (!r.enabled) continue;
                const a = assets.get(r.id), clips = clipsFor(r), s = motion(clips, time, a, a.digits.length > 0);
                if (!rasterRoots.has(r.id)) {
                    ctx.save(); ctx.translate(a.x,a.y);
                    for (const c of clips) if(time>=c.start&&(time<c.start+c.duration||holds(c.options.kind)))
                        decoration(ctx,r,a.width,a.height,c,progress(c,time),1);
                    ctx.restore();
                    continue;
                }
                const frame = blank(r.id + "-frame", a.width, a.height), f = frame.getContext("2d"); f.drawImage(image(a.raw), 0, 0);
                if (r.role === "Group") for (const child of data.regions.filter(c => c.parentId === r.id && c.enabled).slice().reverse()) applyArea(frame, child, a, time, clipsFor(child));
                const number = blank(r.id + "-number", a.width, a.height);
                const numeric=digits(number.getContext("2d"), r, a, clips, time);
                if (numeric) { f.clearRect(0, 0, a.width, a.height); f.drawImage(number, 0, 0); }
                const specialClip=rasterMotion(clips,time);
                multiply(frame, image(numeric?(a.numericShape??a.shape):a.shape)); const masks = maskCoverage(r, a, time, r.id + "-masks"); multiply(frame, masks);
                ctx.save(); ctx.translate(a.x, a.y); transform(ctx, local(a), s);crop(ctx,local(a),s); ctx.globalAlpha = clamp(s.alpha);if(specialClip&&!numeric)drawRasterMotion(ctx,frame,specialClip,time);else ctx.drawImage(frame, 0, 0); ctx.globalAlpha = 1;
                if (r.masks.some(m => m.enabled)) {
                    const decor = blank(r.id + "-decor", a.width, a.height), d = decor.getContext("2d");
                    for (const c of clips) if (time >= c.start && (time < c.start + c.duration || holds(c.options.kind))) decoration(d, r, a.width, a.height, c, progress(c, time), s.alpha);
                    multiply(decor, masks); ctx.drawImage(decor, 0, 0);
                } else for (const c of clips) if (time >= c.start && (time < c.start + c.duration || holds(c.options.kind))) decoration(ctx, r, a.width, a.height, c, progress(c, time), s.alpha);
                ctx.restore();
            }
        }
        if (sourceCoverage) {
            // Keep the existing transparency guard outside authored animation areas.
            // New motion and ornaments may intentionally extend past the original alpha.
            const areas = data.regions.filter(r => visible(r) && clipsFor(r).some(c =>
                (newEffects.has(c.options.kind) || c.allowTransparentMotion) && time >= c.start && (time < c.start + c.duration || holds(c.options.kind))));
            if (areas.length === 0) multiply(canvas, sourceCoverage);
            else {
                const coverage = copy("motion-source-coverage", sourceCoverage), mask = coverage.getContext("2d");
                mask.fillStyle = "white";
                for (const r of areas) {
                    const a = assets.get(r.id);
                    mask.fillRect(a.x-a.width, a.y-a.height, a.width*3, a.height*3);
                }
                multiply(canvas, coverage);
            }
        }
        drawBlurFocus();
        if (plan.enabled && plan.exitFade && time >= B) {
            const alpha = plan.exitFrames <= 1 ? 0 : clamp((plan.endFrame - 1 - time * fps) / (plan.exitFrames - 1));
            ctx.globalCompositeOperation = "destination-in"; ctx.globalAlpha = alpha; ctx.fillStyle = "white"; ctx.fillRect(0, 0, canvas.width, canvas.height); ctx.globalCompositeOperation = "source-over"; ctx.globalAlpha = 1;
        }
    }
    const focus = data.blurFocus;
    const focusRegion = id => data.regions.find(region => region.id === id);
    const focusPixels = bounds => ({
        x:bounds.x * canvas.width, y:bounds.y * canvas.height,
        width:bounds.width * canvas.width, height:bounds.height * canvas.height
    });
    const interpolateFocus = (a,b,p) => ({x:a.x+(b.x-a.x)*p,y:a.y+(b.y-a.y)*p,
        width:a.width+(b.width-a.width)*p,height:a.height+(b.height-a.height)*p});
    const focusBounds = region => focusPixels(region.bounds);
    const blurRegion = focus && focusRegion(focus.backgroundId);
    const background = !!(focus?.wholeFrame || blurRegion);
    const focusSteps = focus?.steps.map((step,index) => ({ ...step, directSlot:step.directSlot??index+1, region: focusRegion(step.regionId) })) ?? [];
    const cleanFocus = -2;
    const timelineBeforeFocus = !!background && focus.playTimelineBeforeFocus === true;
    let heldTimeline = null;
    let focusIndex = cleanFocus, focusFrom = [], graphicFrom = [], blurFrom = 0, focusChange = 0, focusStarted = false;
    const focusZoomMs = 1000 * (focus?.transitionFrames ?? Math.max(1,Math.round((focus?.seconds ?? .45)*fps))) / fps;
    const focusProgress = now => focusStarted ? clamp((now - focusChange) / focusZoomMs) : 1;
    const focusEase = now => { const p = focusProgress(now); return p * p * (3 - 2 * p); };
    const focusBlur = now => {
        const eased = focusEase(now);
        return blurFrom * (1 - eased) + (focusIndex === cleanFocus ? 0 : eased);
    };
    function focusWeights(now) {
        const eased = focusEase(now);
        return focusSteps.map((_, i) => (focusFrom[i] ?? 0) * (1 - eased) + (i === focusIndex ? eased : 0));
    }
    function graphicBlend(step,index,now) {
        if(!step.graphic)return 0;
        const old=graphicFrom[index]??0;
        return index === focusIndex ? old + (1 - old) * focusEase(now) : old;
    }
    const canControlFocus = () => background && focusSteps.length && loaded && !waitingForProgram && programActive !== false &&
        !(obsHost && programActive === null && data.playback.replayOnShow);
    function selectFocus(index) {
        if (!canControlFocus()) return;
        if (index === focusIndex) return;
        const now = performance.now();
        if (timelineBeforeFocus && heldTimeline === null) {
            const current = sample(elapsed());
            heldTimeline = plan.enabled && (current.rest || current.time < A || current.time >= B)
                ? sample(A)
                : current;
        }
        focusFrom = focusWeights(now);
        graphicFrom = focusSteps.map((step,i)=>focusFrom[i]>0?graphicBlend(step,i,now):0);
        blurFrom = focusBlur(now);
        focusIndex = index;
        focusChange = now;
        focusStarted = true;
        lastFrame = -1;
    }
    function moveFocus(direction) {
        const index = focusIndex < 0 ? (direction > 0 ? 0 : focusSteps.length - 1) : focusIndex + direction;
        selectFocus(index >= 0 && index < focusSteps.length ? index : cleanFocus);
    }
    function drawBlurFocus() {
        if (!background || !focusStarted || waitingForProgram || programActive === false || manualTime !== null || manualElapsed !== null)
            return;
        const now = performance.now();
        if (focusIndex === cleanFocus && focusProgress(now) >= 1) return;
        const snapshot = copy("blur-focus-scene", canvas);
        const amount = focus.blurPixels * focusBlur(now);
        if (amount > 0) {
            const composite = blank("blur-focus-composite", canvas.width, canvas.height);
            const paint = composite.getContext("2d");
            paint.filter = `blur(${amount}px)`;
            paint.drawImage(snapshot, 0, 0);
            ctx.save();
            if (blurRegion) ctx.clip(shape(blurRegion, focusBounds(blurRegion)), "evenodd");
            ctx.globalCompositeOperation = "source-atop";
            ctx.drawImage(composite, 0, 0);
            ctx.restore();
        }
        const weights = focusWeights(now);
        const layers = focusSteps.map((step, i) => ({ step, i })).filter(({step,i}) => step.region && weights[i] > 0);
        layers.sort((a, b) => Number(a.i === focusIndex) - Number(b.i === focusIndex));
        for (const { step, i } of layers) {
            const weight = weights[i];
            const area = focusBounds(step.region);
            const presetScale = step.scale ?? 1;
            const end = step.target ? focusPixels(step.target) : { x:area.x-area.width*(presetScale-1)/2,
                y:area.y-area.height*(presetScale-1)/2,width:area.width*presetScale,height:area.height*presetScale };
            const current = interpolateFocus(area,end,weight), scale = current.width/area.width;
            const opacity = step.entrance === "FadeZoom" ? weight * weight : weight;
            const swap = graphicBlend(step,i,now);
            // Combine the two premultiplied contributions before drawing over the blurred scene.
            const mix = swap > 0 && swap < 1 ? blank("blur-focus-mix", canvas.width, canvas.height) : null;
            const target = mix ? mix.getContext("2d") : ctx;
            function transformMotion() {
                if(step.entrance === "SlideZoom") target.translate(0, (step.slideAmount ?? .65) * (1-weight) * area.height);
                if(step.entrance === "RotateZoom") {
                    const cx=current.x+current.width/2, cy=current.y+current.height/2;
                    target.translate(cx,cy); target.rotate((step.rotationDegrees ?? -24)*(1-weight)*Math.PI/180); target.translate(-cx,-cy);
                }
            }
            if (swap < 1) {
                target.save();
                transformMotion();
                target.globalAlpha = opacity * (1 - swap);
                target.translate(current.x,current.y); target.scale(scale,scale); target.translate(-area.x,-area.y);
                const outline=shape(step.region,area);
                const visible=step.clip?interpolateFocus(area,focusPixels(step.clip),weight):null;
                const trim=visible?{x:area.x+(visible.x-current.x)/scale,y:area.y+(visible.y-current.y)/scale,
                    width:visible.width/scale,height:visible.height/scale}:null;
                const clipTrim=pad=>{target.beginPath();target.rect(trim.x-pad,trim.y-pad,trim.width+2*pad,trim.height+2*pad);target.clip();};
                target.save();
                if(trim)clipTrim(0);
                target.clip(outline, "evenodd");
                target.drawImage(snapshot, 0, 0);
                target.restore();
                if (step.stroke && step.stroke.highlight !== false) {
                    target.strokeStyle=step.stroke.color;target.lineWidth=step.stroke.width/scale;
                    if(trim&&step.region.shape==="Rectangle")target.strokeRect(trim.x,trim.y,trim.width,trim.height);
                    else{if(trim)clipTrim(target.lineWidth/2);target.stroke(outline);}
                }
                target.restore();
            }
            if (swap > 0) {
                const graphic=step.graphic;
                const b=focusPixels(interpolateFocus(graphic.startBounds??graphic.bounds,graphic.bounds,weight));
                const visible=graphic.clip?focusPixels(interpolateFocus(graphic.startClip??graphic.startBounds??graphic.bounds,graphic.clip,weight)):b;
                target.save();
                if (mix) target.globalCompositeOperation = "lighter";
                transformMotion();
                target.globalAlpha = opacity * swap;
                target.save();
                if(graphic.clip){target.beginPath();target.rect(visible.x,visible.y,visible.width,visible.height);target.clip();}
                target.drawImage(image(graphic.image),b.x,b.y,b.width,b.height);
                target.restore();
                if(step.stroke && step.stroke.graphic !== false){target.strokeStyle=step.stroke.color;target.lineWidth=step.stroke.width;target.strokeRect(visible.x,visible.y,visible.width,visible.height);}
                target.restore();
            }
            if (mix) ctx.drawImage(mix, 0, 0);
        }
    }
    let loaded = false, started = performance.now(), pausedAt = null, exitAt = null, lastFrame = -1, visible = true, manualTime = null, manualElapsed=null;
    const activeStorageKey="LiveCG.programActive:"+data.sourceName;
    function storedActive(){try{const v=window.sessionStorage?.getItem(activeStorageKey);return v==="true"?true:v==="false"?false:null;}catch{return null;}}
    // OBS sends activation edges, but a newly opened/reloaded page may not receive its current state.
    const hasDigitRoll = data.regions.some(region => region.enabled && region.clips.some(
        clip => clip.enabled && clip.options.kind === "DigitRoll"));
    let obsHost=!!window.obsstudio,programActive=obsHost?storedActive():null;
    const awaitingActivation = () => obsHost && (programActive === false || (hasDigitRoll || background) && programActive === null);
    let waitingForProgram = data.playback.replayOnShow && awaitingActivation();
    const elapsed = () => waitingForProgram&&data.playback.replayOnShow?0:((pausedAt ?? performance.now()) - started) / 1000;
    const sample = e => {
        if (!plan.enabled) return { time: Math.min(e, END - 1 / fps), phase: e >= END ? "완료" : "전체 재생" };
        if (exitAt !== null && e >= exitAt) return { time: Math.min(END, B + e - exitAt), phase: e - exitAt >= END - B ? "퇴장 완료" : "퇴장" };
        const at=e<A?0:(e-A)%CYCLE, rest=e>=A&&REST>0&&at>=LOOP-1e-9;
        return { time: e < A ? e : Math.min(B-1/fps,A+at), rest, phase: e < A ? "등장" : rest?"쉬기":exitAt === null ? "반복" : "반복 끝 대기" };
    };
    const afterFocus = plan.enabled ? A : END;
    function finishFocus(now) {
        if (heldTimeline === null || focusIndex !== cleanFocus || focusProgress(now) < 1) return;
        heldTimeline = null;
        started = now - afterFocus * 1000;
        pausedAt = null;
        exitAt = null;
        lastFrame = -1;
    }
    const displayedSample = () => manualElapsed === null && heldTimeline !== null ? heldTimeline : sample(manualElapsed ?? elapsed());
    const api = {
        restart() { waitingForProgram=false;started = performance.now(); pausedAt = null; exitAt = null; manualTime = null; manualElapsed=null;lastFrame = -1; focusIndex=cleanFocus;focusStarted=false;focusFrom=[];graphicFrom=[];blurFrom=0;heldTimeline=null; },
        focusNext() { moveFocus(1); },
        focusPrevious() { moveFocus(-1); },
        focusDirect(slot) {
            const index = focusSteps.findIndex(step => step.directSlot === slot);
            if (index >= 0) selectFocus(index === focusIndex ? cleanFocus : index);
        },
        focusReset() { selectFocus(-1); },
        focusHome() { selectFocus(cleanFocus); },
        exit() { if(data.playback.exitEnabled===false)return; if (pausedAt !== null) api.resume(); const e = elapsed(); manualTime = null; if (exitAt === null) exitAt = data.playback.exitAtLoopEnd ? (e < A ? A + LOOP : sample(e).rest?e:A + Math.floor((e - A) / CYCLE + 1e-9)*CYCLE+LOOP) : e; },
        pause() { if (pausedAt === null) pausedAt = performance.now(); },
        resume() { if (pausedAt !== null) { started += performance.now() - pausedAt; pausedAt = null; } manualTime = null;manualElapsed=null; },
        togglePause() { pausedAt === null ? api.pause() : api.resume(); },
        seek(seconds) { api.pause(); manualElapsed=null;manualTime = clamp(Number(seconds) || 0, 0, END); lastFrame = -1; if (loaded) render(manualTime); },
        status() { const clock=manualElapsed??elapsed(),s = displayedSample(),now=performance.now(); return { loaded, loopIndex:plan.enabled&&clock>=A?Math.floor((clock-A)/CYCLE):-1, ...s, ...(waitingForProgram&&data.playback.replayOnShow?{phase:"프로그램 대기"}:{}), ...(manualTime !== null ? { time: manualTime, phase: "프레임 확인" } : {}), paused: pausedAt !== null, exitRequested: exitAt !== null, visible,programActive,waitingForProgram, focusIndex, focusWeights:background?focusWeights(now):[], focusGraphic:focusIndex>=0?graphicBlend(focusSteps[focusIndex],focusIndex,now):0, focusBlur:background?focusBlur(now):0, error: api.error ?? null }; },
        // Deterministic frame rendering is also used by browser/native regression checks.
        renderAt(seconds) { if (!loaded) throw new Error("이미지를 읽는 중입니다."); api.seek(seconds); return api.status(); },
        renderElapsedAt(seconds) { if(!loaded)throw new Error("이미지를 읽는 중입니다.");api.pause();manualTime=null;manualElapsed=Math.max(0,Number(seconds)||0);lastFrame=-1;const s=sample(manualElapsed);render(s.time,s.rest);return api.status(); }
    };
    window.LiveCG = api;
    const focusKeys = { ArrowRight:"focusNext", ArrowLeft:"focusPrevious", KeyB:"focusReset" };
    window.addEventListener("keydown", e => {
        if(e.ctrlKey||e.altKey||e.metaKey)return;
        const slot=/^Digit([1-9])$/.exec(e.code);
        if(e.code==="KeyR")api.restart();
        else if(e.code==="KeyE")api.exit();
        else if(e.code==="Space")api.togglePause();
        else if(focus&&slot){if(!e.repeat)api.focusDirect(Number(slot[1]));}
        else if(focus&&focusKeys[e.code]){if(!e.repeat)api[focusKeys[e.code]]();}
        else return;
        e.preventDefault();
    });
    window.addEventListener("obsSourceVisibleChanged", e => { if(typeof e.detail?.visible!=="boolean")return;const now=e.detail.visible;if(now===visible)return;visible=now;if(now&&data.playback.replayOnShow&&!obsHost)api.restart(); });
    window.addEventListener("obsSourceActiveChanged",e=>{if(typeof e.detail?.active!=="boolean")return;obsHost=true;const next=e.detail.active;try{window.sessionStorage?.setItem(activeStorageKey,String(next));}catch{}if(next===programActive)return;programActive=next;lastFrame=-1;if(!data.playback.replayOnShow){waitingForProgram=false;if(next&&background)api.restart();return;}api.restart();waitingForProgram=!next;});
    window.addEventListener("LiveCGControl", e => {
        const v = e.detail ?? {};
        if (v.target && v.target !== "all" && v.target !== data.sourceName) return;
        const direct=/^focusDirect([1-9])$/.exec(v.command);
        if (direct||["focusNext", "focusPrevious", "focusReset", "focusHome"].includes(v.command)) {
            if (!background || !focusSteps.length || (window.LiveCGManagedFrame && !v.fromLoader)) return;
            if (v.onProgram === true) { programActive=true; waitingForProgram=false; }
            if(direct)api.focusDirect(Number(direct[1]));else api[v.command]();
        } else if (["restart", "exit", "pause", "resume"].includes(v.command)) api[v.command]();
    });
    const names = new Set([data.source]);
    for(const step of focusSteps)if(step.graphic)names.add(step.graphic.image);
    for (const a of data.assets) { for (const key of ["raw", "shape", "numericShape", "image", "backing", "erase", "fill", "digitErase", "digitFill"]) if(a[key])names.add(a[key]); for(const glyph of a.rollGlyphs??[])names.add(glyph.image); for (const m of a.masks) names.add(m.image);for(const route of a.routes??[])for(const icon of Object.values(route.icons))names.add(icon); }
    Promise.all([...names].map(name => new Promise((resolve, reject) => { const img = new Image(); img.onload = () => { images.set(name, img); resolve(); }; img.onerror = () => reject(new Error("이미지 로드 실패: " + name)); img.src = name; }))).then(() => {
        prepareSourceCoverage();
        loaded = true; api.restart();waitingForProgram=data.playback.replayOnShow&&awaitingActivation(); const credit = document.getElementById("credit"); if (credit) credit.textContent = data.credit;
        document.title = "LiveCG-EFF · " + data.credit;
        function tick() {
            try {
                const now = performance.now();
                finishFocus(now);
                const s = displayedSample(), time = manualTime ?? s.time, frame = Math.floor(time * fps + 1e-7), rest=manualTime===null&&s.rest;
                // Keep the price readable while letting the rest of the scene wait on its entrance frame.
                const parked = data.playback.replayOnShow && awaitingActivation() && manualTime === null && manualElapsed === null;
                const movingFocus = focusStarted && programActive !== false && manualTime === null && manualElapsed === null &&
                    now <= focusChange + focusZoomMs;
                const settledFocus = !movingFocus && lastFrame === "focus-transition";
                const key = parked ? "obs-preview" : movingFocus ? "focus-transition" : frame + (rest ? ":rest" : "");
                if (movingFocus || settledFocus || key !== lastFrame) {
                    render(parked ? 0 : frame / fps, !parked && rest, parked && hasDigitRoll);
                    lastFrame = key;
                }
                const label = document.getElementById("status"); if (label) label.textContent = `${s.phase} · ${time.toFixed(2)}초`;
                requestAnimationFrame(tick);
            } catch (error) { fail(error); }
        }
        tick();
    }).catch(fail);
    function fail(error) { api.error = String(error); const el = document.getElementById("error"); el.textContent = "LiveCG 오류: " + error.message; el.style.display = "block"; console.error(error); }
})();
