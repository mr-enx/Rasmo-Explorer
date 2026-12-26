import {Editor} from '@tiptap/core'
import StarterKit from '@tiptap/starter-kit'
import {TextStyleKit} from '@tiptap/extension-text-style'
import TextAlign from '@tiptap/extension-text-align'
import ImageExtension from '@tiptap/extension-image'
import {TableKit} from '@tiptap/extension-table'
import Highlight from '@tiptap/extension-highlight'
import {createElement, Undo2,Redo2,Printer,Bold,Italic,Underline,Minus,Plus,ChevronDown,ChevronUp,Highlighter,Baseline,
  Link2,ImagePlus,Table2,AlignLeft,List,ListOrdered,RemoveFormatting,
  ArrowRightToLine,ArrowLeftToLine,Download,Check,Save,PanelLeft,Search,X,ALargeSmall} from 'lucide'
import {makeDocx} from './word.js'

const $=id=>document.getElementById(id)
const host=window.chrome.webview, title=$('title'),bar=$('bar'),popup=$('popup')
let editor,key,folder,zoom='100%',match=0,blocks=[],ready=false
const send=(action,fields={})=>host.postMessage({action,key,...fields})
const actions=new Map()
function icon(name,size=17){
  const el=createElement(name)
  el.setAttribute('width',size);el.setAttribute('height',size);el.setAttribute('stroke-width',1.85)
  return el
}
function button(parent,label,art,action) {
  const b=document.createElement('button')
  b.type='button'; b.title=label;b.setAttribute('aria-label',label)
  b.append(art?icon(art):label)
  b.onmousedown=e=>e.preventDefault()
  b.onclick=()=>{popup.hidden=true;action(b)}
  parent.append(b)
  return b
}
function state(text,art=Check){$('state').replaceChildren(icon(art,15),text)}
function resizeTitle(){title.style.width=Math.max(138,Math.min(410,(title.value.length+2)*10))+'px'}
let dirty=false,saveTimer,deadline,outlineTimer
function queueSave(){
  if(!ready)return
  if(!dirty){dirty=true;state('Saving…',Save);deadline=setTimeout(save,700)}
  clearTimeout(saveTimer)
  saveTimer=setTimeout(save,120)
}
function save(){
  clearTimeout(saveTimer);clearTimeout(deadline)
  if(!ready || !dirty)return true
  const doc=editor.state.doc
  const preview=doc.textBetween(0,Math.min(doc.content.size,400),'\n\n').slice(0,200)
  const data=JSON.stringify({title:title.value,preview,doc:editor.getJSON()})
  if(data.length>30000000){state('Document too large to save',X);return false}
  send('save',{data});dirty=false;return true
}
function flush(){if(save())send('flush')}
title.oninput=()=>{resizeTitle();queueSave()}
title.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();editor.commands.focus()}}
async function download() {
  const initial=key
  try {
    flush()
    const base64=await makeDocx(title.value,editor.getJSON())
    if(initial===key) send('export',{title:title.value||folder,base64})
  }catch(e){state('Export failed',X);alert(e.message)}
}
const cmd=fn=>()=>fn(editor.chain().focus()).run()
function select(label,values,action) {
  const s=document.createElement('select')
  s.title=label;s.setAttribute('aria-label',label)
  for(const value of values) s.add(new Option(value,value))
  s.onchange=()=>action(s.value);bar.append(s);return s
}
const sep=()=>{const el=document.createElement('i');el.className='sep';bar.append(el)}
function positionMenu(b){
  popup.hidden=false
  const rect=b.getBoundingClientRect()
  popup.style.left=Math.max(3,Math.min(rect.left,innerWidth-popup.offsetWidth-6))+'px'
  popup.style.top=Math.max(4,Math.min(innerHeight-popup.offsetHeight-5,rect.bottom+5))+'px'
}
function menu(b,entries){
  popup.replaceChildren();popup.className=''
  for(const [name,fn,hint] of entries){
    const item=button(popup,name,null,fn)
    if(hint){const k=document.createElement('small');k.textContent=hint;item.append(k)}
  }
  positionMenu(b)
}
document.addEventListener('mousedown',e=>{if(!popup.contains(e.target))popup.hidden=true})
function palette(b,marker) {
  popup.replaceChildren();popup.className='palette'
  for(const c of ['#111111','#555555','#999999','#cccccc','#eeeeee','#ffffff','#b91c1c','#c2410c','#ca8a04','#15803d','#1d4ed8','#6b21a8',
    '#ef4444','#fb923c','#facc15','#4ade80','#38bdf8','#a78bfa','#fecaca','#fed7aa','#fff475','#bbf7d0','#bfdbfe','#e9d5ff']){
    const option=button(popup,c,null,()=>{
      const chain=editor.chain().focus()
      if(marker)chain.setHighlight({color:c}).run()
      else chain.setColor(c).run()
      b.style.setProperty('--ink',c)
    })
    option.textContent='';option.style.background=c
  }
  button(popup,'Remove color',X,cmd(c=>marker?c.unsetHighlight():c.unsetColor()))
  positionMenu(b)
}
function ask(heading,fields,done,action='Insert') {
  const dialog=$('dialog')
  dialog.querySelector('h3').textContent=heading
  $('formFields').replaceChildren()
  const inputs=fields.map(([name,value,type='text'])=>{
    const label=document.createElement('label');label.textContent=name
    const input=document.createElement('input')
    input.type=type;input.value=value;input.required=true
    input.onkeydown=e=>{if(e.key==='Enter'){e.preventDefault();$('submit').click()}}
    if(type==='number'){input.min=1;input.max=20}
    label.append(input);$('formFields').append(label)
    return input
  })
  $('submit').textContent=action
  dialog.returnValue=''
  dialog.onclose=()=>{if(dialog.returnValue==='ok')done(...inputs.map(i=>i.value))}
  dialog.showModal();inputs[0]?.focus()
}
function link(){
  ask('Insert link',[['Web address',editor.getAttributes('link').href||'https://']],href=>{
    if(/^https?:\/\/\S+$/i.test(href)){
      const chain=editor.chain().focus().extendMarkRange('link')
      if(editor.state.selection.empty && !editor.isActive('link')) chain.insertContent({type:'text',text:href,marks:[{type:'link',attrs:{href}}]}).run()
      else chain.setLink({href}).run()
    }
  })
}
function table(){
  if(editor.isActive('table')) {
    menu(tableBtn,[['Add row below',cmd(c=>c.addRowAfter())],['Add column',cmd(c=>c.addColumnAfter())],
      ['Delete row',cmd(c=>c.deleteRow())],['Delete column',cmd(c=>c.deleteColumn())],['Delete table',cmd(c=>c.deleteTable())]])
    return
  }
  ask('Insert table',[['Rows','3','number'],['Columns','3','number']],(r,c)=>editor.chain().focus().insertTable({rows:+r,cols:+c,withHeaderRow:true}).run())
}
function insertImage(file) {
  const original=editor
  if(!file || !/^image\/(png|jpeg|webp|gif)$/.test(file.type)) return
  if(file.size>8000000){alert('Choose an image smaller than 8 MB.');return}
  const reader=new FileReader()
  reader.onload=()=>{if(editor===original)editor.chain().focus().setImage({src:reader.result,alt:file.name}).run()}
  reader.readAsDataURL(file)
}
const chooseImage=()=>$('image').click()
$('image').onchange=e=>{insertImage(e.target.files[0]);e.target.value=''}
const undo=cmd(c=>c.undo()),redo=cmd(c=>c.redo()),clear=cmd(c=>c.unsetAllMarks().clearNodes())
const direction=d=>cmd(c=>c.setTextDirection(d).setTextAlign(d==='rtl'?'right':'left'))
const showOutline=()=>{document.querySelector('aside').hidden=!document.querySelector('aside').hidden;setZoom(zoom)}
function setZoom(value){
  zoom=value
  const scale= value==='Fit'?1:parseInt(value)/100
  document.documentElement.style.setProperty('--zoom',scale)
  zoomList.value=value
}
function find(step=0){
  $('find').hidden=false
  const s=$('query').value.toLocaleLowerCase(),results=[]
  if(s)editor.state.doc.descendants((node,pos)=>{
    if(!node.isText)return
    const text=node.text.toLocaleLowerCase()
    for(let i=text.indexOf(s);i>=0;i=text.indexOf(s,i+s.length))results.push(pos+i)
  })
  match=step && results.length?(match+step+results.length)%results.length:0
  $('results').textContent=s?(results.length?match+1:0)+' / '+results.length:''
  if(results.length){
    const from=results[match]
    editor.commands.setTextSelection({from,to:from+s.length})
    const rect=editor.view.coordsAtPos(from)
    $('scroll').scrollBy({top:rect.top-innerHeight/2,behavior:'smooth'})
  }
  $('query').focus()
}
const hideFind=()=>{$('find').hidden=true;editor.commands.focus()}
$('query').oninput=()=>find()
$('query').onkeydown=e=>{if(e.key==='Enter')find(e.shiftKey?-1:1)}
button($('find'),'Previous',ChevronUp,()=>find(-1))
button($('find'),'Next',ChevronDown,()=>find(1))
button($('find'),'Close',X,hideFind)
button($('closeOutline'),'Hide outline',X,showOutline)
bar.hidden=true
button($('actions'),'Formatting toolbar',ALargeSmall,b=>{
  bar.hidden=!bar.hidden
  b.classList.toggle('on',!bar.hidden)
  positionTools()
})
button($('actions'),'Save locally',Save,flush)
const downloadBtn=button($('actions'),'Download Word document',Download,download)
downloadBtn.className='primary';downloadBtn.append('DOCX')
const menus={
  File:[['Rename',()=>title.select()],['Save locally',flush,'Ctrl+S'],['Download Microsoft Word (.docx)',download],['Print',()=>window.print(),'Ctrl+P']],
  Edit:[['Undo',undo,'Ctrl+Z'],['Redo',redo,'Ctrl+Y'],['Select all',cmd(c=>c.selectAll()),'Ctrl+A'],['Find',()=>find(),'Ctrl+F']],
  View:[['Toggle outline',showOutline],['Toggle ruler',()=>{$('ruler').hidden=!$('ruler').hidden}],['Fit width',()=>setZoom('Fit')],['Actual size',()=>setZoom('100%')]],
  Insert:[['Image',chooseImage],['Table',table],['Link',link,'Ctrl+K'],['Horizontal line',cmd(c=>c.setHorizontalRule())]],
  Format:[['Bold',cmd(c=>c.toggleBold()),'Ctrl+B'],['Italic',cmd(c=>c.toggleItalic()),'Ctrl+I'],['Underline',cmd(c=>c.toggleUnderline()),'Ctrl+U'],
    ['Strikethrough',cmd(c=>c.toggleStrike())],['Right to left',direction('rtl')],['Left to right',direction('ltr')],['Remove link',cmd(c=>c.unsetLink())],['Clear formatting',clear]],
  Tools:[['Word count',()=>{ask('Word count',[],()=>{},'OK');$('formFields').textContent=$('count').textContent}],['Toggle spell check',()=>{editor.view.dom.spellcheck=!editor.view.dom.spellcheck}]]
}
for(const [name,items] of Object.entries(menus))button($('menus'),name,null,b=>menu(b,items))
button(bar,'Document outline',PanelLeft,showOutline)
const undoBtn=button(bar,'Undo (Ctrl+Z)',Undo2,undo)
const redoBtn=button(bar,'Redo (Ctrl+Y)',Redo2,redo)
button(bar,'Print',Printer,()=>window.print())
button(bar,'Find',Search,()=>find())
sep()
const zoomList=select('Zoom',['Fit','50%','75%','90%','100%','125%','150%','200%'],setZoom)
const styleList=select('Paragraph style',['Normal text','Heading 1','Heading 2','Heading 3','Heading 4'],v=>{
  const c=editor.chain().focus()
  if(v==='Normal text')c.setParagraph().run()
  else c.setHeading({level:+v.slice(-1)}).run()
})
sep()
const fontList=select('Font',['Arial','Segoe UI','Tahoma','Calibri','Georgia','Times New Roman','Courier New','B Nazanin'],v=>editor.chain().focus().setFontFamily(v).run())
fontList.style.width='103px'
sep()
const changeSize=n=>editor.chain().focus().setFontSize(Math.min(120,Math.max(6,Number(n)||11))+'pt').run()
button(bar,'Smaller',Minus,()=>changeSize(+size.value-1))
const size=document.createElement('input');size.type='number';size.title='Font size';size.value='11';size.min=6;size.max=120
size.onchange=()=>changeSize(size.value)
size.onkeydown=e=>{if(e.key==='Enter')size.blur()}
bar.append(size)
button(bar,'Larger',Plus,()=>changeSize(+size.value+1))
sep()
function tool(name,label,art,fn){actions.set(name,button(bar,label,art,cmd(fn)))}
tool('bold','Bold (Ctrl+B)',Bold,c=>c.toggleBold())
tool('italic','Italic (Ctrl+I)',Italic,c=>c.toggleItalic())
tool('underline','Underline (Ctrl+U)',Underline,c=>c.toggleUnderline())
for(const [name,art,marker] of [['Text color',Baseline,false],['Highlight',Highlighter,true]]){
  const b=button(bar,name,art,b=>palette(b,marker));b.className='color';b.style.setProperty('--ink',marker?'#fff475':'#111')
}
sep()
button(bar,'Insert link',Link2,link)
button(bar,'Insert image',ImagePlus,chooseImage)
const tableBtn=button(bar,'Table',Table2,table)
sep()
button(bar,'Alignment',AlignLeft,b=>menu(b,['left','center','right','justify'].map(a=>[a[0].toUpperCase()+a.slice(1),cmd(c=>c.setTextAlign(a))])))
button(bar,'Line spacing',ALargeSmall,b=>menu(b,['1','1.15','1.5','2'].map(n=>[n,cmd(c=>c.setLineHeight(n))])))
button(bar,'Right to left',ArrowLeftToLine,direction('rtl'))
button(bar,'Left to right',ArrowRightToLine,direction('ltr'))
tool('bulletList','Bulleted list',List,c=>c.toggleBulletList())
tool('orderedList','Numbered list',ListOrdered,c=>c.toggleOrderedList())
button(bar,'Clear formatting',RemoveFormatting,clear)
for(let i=1;i<=7;i++){const n=document.createElement('span');n.textContent=i;$('ruler').append(n)}
function selection(){
  requestAnimationFrame(positionTools)
  for(const [name,b] of actions)b.classList.toggle('on',editor.isActive(name))
  const attr=editor.getAttributes('textStyle')
  const level=editor.getAttributes('heading').level||0
  styleList.selectedIndex=level
  fontList.value=attr.fontFamily||'Arial'
  size.value=parseFloat(attr.fontSize)||[11,24,18,14,12][level]||11
  undoBtn.disabled=!editor.can().undo();redoBtn.disabled=!editor.can().redo()
}
function outline(){
  const text=editor.getText().trim()
  $('count').textContent=(text?text.split(/\s+/).length:0)+' words · '+text.length+' characters'
  const tree=$('outline')
  tree.replaceChildren()
  editor.state.doc.descendants((node,pos)=>{
    if(node.type.name!=='heading'||!node.textContent)return
    const b=button(tree,node.textContent,null,()=>{
      editor.commands.focus(pos+1)
      editor.view.nodeDOM(pos)?.scrollIntoView({behavior:'smooth',block:'center'})
    })
    b.dir='auto';b.style.paddingInlineStart=(node.attrs.level-1)*11+6+'px'
  })
  if(!tree.childNodes.length)tree.textContent='Headings you add to the document will appear here.'
}
window.addEventListener('keydown',e=>{
  if(!ready)return
  if(e.key==='Escape'){popup.hidden=true;if(!$('find').hidden)hideFind()}
  if(!e.ctrlKey)return
  const actions={KeyS:flush,KeyF:()=>find(),KeyK:link,KeyP:()=>window.print()}
  if(actions[e.code]){e.preventDefault();actions[e.code]()}
},true)
function load(msg){
  clearTimeout(outlineTimer)
  ready=false
  popup.hidden=true;$('find').hidden=true
  if($('dialog').open)$('dialog').close('cancel')
  editor?.destroy()
  const stored=msg.data?JSON.parse(msg.data):null
  key=msg.key;folder=msg.title
  title.value=stored?.title??folder
  resizeTitle()
  $('path').textContent=folder
  editor=new Editor({
    element:$('paper'),textDirection:'auto',content:stored?.doc||{type:'doc',content:[{type:'paragraph'}]},
    extensions:[StarterKit.configure({heading:{levels:[1,2,3,4]},link:{openOnClick:false}}),TextStyleKit,TextAlign.configure({types:['heading','paragraph']}),
      ImageExtension.configure({allowBase64:true}),TableKit,Highlight.configure({multicolor:true})],
    editorProps:{attributes:{spellcheck:'true','aria-label':'Document body'},handlePaste(view,event){
      const file=event.clipboardData.files[0]
      if(file?.type.startsWith('image/')){insertImage(file);return true}
      return false
    }},
    onUpdate(){if(ready){
      queueSave()
      clearTimeout(outlineTimer)
      outlineTimer=setTimeout(()=>{if(ready)outline()},140)
      selection()
    }},
    onSelectionUpdate(){if(ready)selection()}
  })
  ready=true
  $('scroll').scrollTop=0
  document.querySelector('aside').hidden=true
  $('ruler').hidden=true
  setZoom('Fit')
  outline();selection();state('Saved on this device')
  if(!stored){dirty=true;flush()}
  editor.commands.focus('start')
}
host.addEventListener('message',({data:msg})=>{
  try{
    if(msg.action==='drain'){send('drained',{id:msg.id,ok:save()?'yes':'no'});return}
    if(msg.action==='load'){if(!save())return;load(msg)}
    if(msg.key && msg.key!==key)return
    if(msg.action==='saved' && !dirty)state('Saved on this device')
    if(msg.action==='exported')state('Word document saved')
    if(msg.action==='error')state(msg.message,X)
    if(msg.action==='hide'){if(!save())return;clearTimeout(outlineTimer);quick.hidden=bubble.hidden=insertTools.hidden=popup.hidden=true;ready=false;editor?.destroy();editor=null}
  }catch(e){state(e.message,X);send('failed',{message:e.message})}
})
window.addEventListener('resize',()=>{if(ready && zoom==='Fit')setZoom('Fit')})

const floating=id=>{
  const el=document.createElement('div')
  el.id=id; el.hidden=true; document.body.append(el)
  return el
}
const insertTools=floating('blocks'),bubble=floating('bubble'),quick=floating('quick')
button(quick,'Table',Table2,table)
button(quick,'Image',ImagePlus,chooseImage)
button(quick,'Link',Link2,link)
button(insertTools,'Add block',Plus,b=>menu(b,[
  ['Paragraph',cmd(c=>c.setParagraph())],
  ...[1,2,3,4].map(level=>['Heading '+level,cmd(c=>c.setHeading({level})),'H'+level]),
  ['Bulleted list',cmd(c=>c.toggleBulletList())],['Numbered list',cmd(c=>c.toggleOrderedList())],
  ['Code',cmd(c=>c.toggleCodeBlock())],['Quote',cmd(c=>c.toggleBlockquote())],
  ['Table',table],['Image',chooseImage],['Link',link],['Divider',cmd(c=>c.setHorizontalRule())]
]))
for(const [label,art,action] of [
  ['Bold',Bold,cmd(c=>c.toggleBold())],['Italic',Italic,cmd(c=>c.toggleItalic())],
  ['Underline',Underline,cmd(c=>c.toggleUnderline())],['Link',Link2,link],
  ['Highlight',Highlighter,b=>palette(b,true)],['Clear formatting',RemoveFormatting,clear]
])button(bubble,label,art,action)
function positionTools(){
  quick.hidden=insertTools.hidden=bubble.hidden=true
  if(!ready||!editor?.isFocused)return
  const {from,to,empty}=editor.state.selection
  const rect=editor.view.coordsAtPos(from)
  const area=$('scroll').getBoundingClientRect()
  if(rect.top<area.top||rect.top>area.bottom-22)return
  if(empty){
    if(!editor.state.selection.$from.parent.content.size && !editor.isActive('table') && area.width>320){
      quick.hidden=false
      quick.style.left=editor.view.dom.getBoundingClientRect().right-quick.offsetWidth-42+'px'
      quick.style.top=rect.top-4+'px'
    }
    insertTools.hidden=false
    insertTools.style.left=Math.max(area.left,editor.view.dom.getBoundingClientRect().left+6)+'px'
    insertTools.style.top=rect.top-4+'px'
  }else{
    const end=editor.view.coordsAtPos(to)
    bubble.hidden=false
    bubble.style.left=Math.max(3,Math.min(innerWidth-bubble.offsetWidth-4,(rect.left+end.right-bubble.offsetWidth)/2))+'px'
    bubble.style.top=Math.max(3,rect.top-bubble.offsetHeight-7)+'px'
  }
}
$('scroll').addEventListener('scroll',()=>{popup.hidden=true;positionTools()})
for(const event of ['resize','focusin','focusout','mouseup'])window.addEventListener(event,()=>requestAnimationFrame(positionTools))
