(function(root){
  'use strict';
  const amount=s=>{const text=String(s||'').trim(),n=Number(/,\d{1,2}$/.test(text)&&!text.includes('.')?text.replace(',','.'):text.replaceAll(',',''));return Number.isFinite(n)&&n>=0?n:null;};
  function parse(raw){
    raw=String(raw||'').slice(0,30000);const lines=raw.split(/\r?\n/),warnings=[];
    const id=[...raw.matchAll(/\b(?:B[O0]L|(?:scale\s*)?ticket\s*(?:no\.?|number|#)?)[ \t:#.-]*\s*([A-Z0-9][A-Z0-9-]{3,39})\b/ig)].find(match=>/\d/.test(match[1]));
    const numericId=raw.match(/\b(?:B[O0]L|(?:scale\s*)?ticket\s*(?:no\.?|number|#)?)[ \t:#.-]*(\d[\d \t]*\d)[ \t]*$/im)?.[1]?.replace(/[ \t]/g,'');
    const weight=label=>{for(let i=0;i<lines.length;i++){
      const pattern=label==='tare'?'(?:tare|are)':label==='net'?'(?:net|jet)':label,match=lines[i].match(new RegExp('\\b'+pattern+'\\b\\s*(?:weight|wt\\.?)?\\s*[:=]?\\s*(.*)','i'));if(!match)continue;
      const tail=match[1],numbers=(tail.match(/\d[\d,]*(?:\.\d+)?/g)||[]).map(amount);if(!numbers.length)continue;
      if(/\b(?:kg|kilograms?|metric)\b/i.test(tail)){warnings.push('Metric weights need manual conversion to US short tons.');continue;}
      const pounds=/\b(?:lbs?\.?|pounds?)\b/i.test(tail)||/\b(?:lbs?|pounds)\b/i.test(lines.slice(Math.max(0,i-5),i+1).join(' '));
      if(numbers.length>=2&&numbers[0]>500&&numbers[1]<=250&&Math.abs(numbers[0]/2000-numbers[1])<=.02)return {lb:numbers[0],tons:numbers[1]};
      // Common OCR-damaged row labels are accepted only when both printed weight columns agree.
      if(!new RegExp('^'+label+'\\b','i').test(match[0]))continue;
      if(/\b(?:short\s*)?tons?\b/i.test(tail)&&numbers.length===1)return {lb:null,tons:numbers[0]};
      if(pounds&&numbers[0]<=500000)return {lb:numbers[0],tons:numbers[0]/2000};
    }return null;};
    const gross=weight('gross'),tare=weight('tare'),net=weight('net');let tons=net?.tons??null,grossLb=gross?.lb??null,tareLb=tare?.lb??null;
    if(grossLb!=null&&tareLb!=null){const calculated=(grossLb-tareLb)/2000;if(calculated<=0||calculated>250||tons!=null&&Math.abs(calculated-tons)>.02){warnings.push('Net weight does not match gross minus tare. Verify all weights.');grossLb=tareLb=null;}else tons=calculated;}
    if(tons==null&&!/\b(?:kg|kilograms?|metric|tonnes?)\b/i.test(raw)){const totals=[...new Set([...raw.matchAll(/(?:^|\n)[ \t]*(\d+(?:[.,]\d{1,3})?)[ \t]*(?:short[ \t]*)?tons?\b/ig)].map(m=>amount(m[1])).filter(v=>v>0&&v<=250))];if(totals.length===1)tons=totals[0];}
    if(!(tons>0&&tons<=250))tons=null;
    const date=raw.match(/\b(\d{1,2})[/-](\d{1,2})[/-](20\d{2})\b/);let ticketDate=null;
    if(date){const iso=date[3]+'-'+date[1].padStart(2,'0')+'-'+date[2].padStart(2,'0'),d=new Date(iso+'T00:00:00Z');if(Number.isFinite(d.getTime())&&d.toISOString().slice(0,10)===iso)ticketDate=iso;}
    const time=raw.match(/\b(?:time\s*out|out\s*time|ticket\s*time)\s*[:=]?\s*(\d{1,2}):(\d{2})\s*(AM|PM)?\b/i);let ticketTime=null;
    if(time){let hour=Number(time[1]);if(time[3]&&hour>=1&&hour<=12)hour=hour%12+(time[3].toUpperCase()==='PM'?12:0);if(hour<24&&Number(time[2])<60)ticketTime=String(hour).padStart(2,'0')+':'+time[2];}
    const material=raw.match(/(?:^|\n)\s*(?:product|material)\s*[:#]\s*([^\n]{2,120})/i);
    return {number:numericId&&numericId.length<=40?numericId:id?.[1]||null,tons:tons==null?null:Math.round(tons*1000)/1000,grossLb,tareLb,ticketDate,ticketTime,material:material?.[1]?.trim()||null,warnings};
  }
  let loader;
  function load(){if(root.Tesseract)return Promise.resolve();loader??=new Promise((resolve,reject)=>{const script=document.createElement('script'),timer=setTimeout(()=>{script.remove();loader=null;reject(Error('OCR download timed out.'));},30000);script.src='https://cdn.jsdelivr.net/npm/tesseract.js@5.1.1/dist/tesseract.min.js';script.onload=()=>{clearTimeout(timer);resolve();};script.onerror=()=>{clearTimeout(timer);script.remove();loader=null;reject(Error('OCR could not be loaded. Check your connection.'));};document.head.append(script);});return loader;}
  async function recognize(image,{signal,logger}={}){
    let worker;const abortError=()=>new DOMException('Reading cancelled.','AbortError');
    const cancelled=new Promise((_,reject)=>{if(signal?.aborted)reject(abortError());else signal?.addEventListener('abort',()=>{void worker?.terminate();reject(abortError());},{once:true});});
    const work=(async()=>{await load();if(signal?.aborted)throw abortError();worker=await root.Tesseract.createWorker('eng',1,{logger});if(signal?.aborted){await worker.terminate();throw abortError();}try{
      await worker.setParameters({preserve_interword_spaces:'1'});
      const result=await worker.recognize(image);let text=String(result.data.text||'').slice(0,30000),confidence=Math.max(0,Math.min(100,Number(result.data.confidence)||0));
      // Folded tickets can cause page segmentation to skip the entire weight block.
      // Retry overlapping regions only when the net weight was not recognized.
      if(parse(text).tons==null&&root.createImageBitmap&&root.document){
        let bitmap;
        try{
          bitmap=await root.createImageBitmap(image);
          const canvas=root.document.createElement('canvas');
          for(const top of [.45,.20]){
            if(signal?.aborted)throw abortError();
            const height=Math.min(bitmap.height-top*bitmap.height,bitmap.height*.55),scale=Math.min(3,2000/bitmap.width);
            canvas.width=Math.round(bitmap.width*scale);canvas.height=Math.round(height*scale);
            canvas.getContext('2d').drawImage(bitmap,0,bitmap.height*top,bitmap.width,height,0,0,canvas.width,canvas.height);
            await worker.setParameters({preserve_interword_spaces:'1',tessedit_pageseg_mode:'6'});
            const retry=await worker.recognize(canvas),retryText=String(retry.data.text||'').slice(0,15000),parsed=parse(retryText);
            if(parsed.tons!=null){
              const combined=(text+'\n'+retryText).slice(0,30000);
              if(parse(combined).tons===parsed.tons){text=combined;confidence=Math.min(confidence,Math.max(0,Math.min(100,Number(retry.data.confidence)||0)));break;}
            }
          }
        }catch(error){if(signal?.aborted)throw abortError();}finally{bitmap?.close();}
      }
      return {text,confidence};
    }finally{await worker.terminate();}})();
    return Promise.race([work,cancelled]);
  }
  root.DispatchTicketOcr={parse,recognize};if(typeof module==='object')module.exports={parse};
})(typeof window==='undefined'?globalThis:window);
