import { Document, Packer, TextRun, Paragraph, HeadingLevel, ExternalHyperlink, ImageRun,
  Table, TableRow, TableCell, WidthType, LevelFormat, AlignmentType } from 'docx'

let colors
function hex(css) {
  if (!css) return undefined
  const c=colors??=document.createElement('canvas').getContext('2d')
  c.fillStyle='#000000'
  c.fillStyle=css
  return c.fillStyle.slice(1)
}
function direction(node) {
  const d=node.attrs?.dir
  if (d==='rtl'||d==='ltr') return d
  const text=(node.content||[]).map(child=>child.text||'').join('')
  return /[\u0590-\u08ff]/u.test(text.match(/\p{L}/u)?.[0]||'')?'rtl':'ltr'
}
function run(node,level) {
  if(node.type==='hardBreak') return new TextRun({break:1})
  const marks=Object.fromEntries((node.marks||[]).map(m=>[m.type,m.attrs||{}]))
  const style=marks.textStyle||{}
  const rtl=/[\u0590-\u08ff]/.test(node.text)
  const pt=style.fontSize?parseFloat(style.fontSize)*(style.fontSize.endsWith('px') ? .75 : 1):[11,24,18,14][level]||11
  const size=Math.round((pt||11)*2)
  const bold=!!marks.bold||level>0
  const text=new TextRun({
    text:node.text||'',font:style.fontFamily?.replace(/["']/g,'')||'Arial',size,sizeComplexScript:size,
    bold,boldComplexScript:bold,italics:!!marks.italic,italicsComplexScript:!!marks.italic,
    underline:marks.underline||marks.link?{}:undefined,strike:!!marks.strike,
    color:hex(style.color)||(marks.link?'1155CC':'111111'),
    shading:marks.highlight?{type:'clear',fill:hex(marks.highlight.color)||'FFF475'}:undefined,
    rightToLeft:rtl||undefined,language:rtl?{value:'fa-IR',bidirectional:'fa-IR'}:undefined,
  })
  const href=marks.link?.href
  return /^(https?:|mailto:)/i.test(href)?new ExternalHyperlink({link:href,children:[text]}):text
}
async function image(node) {
  const src=node.attrs.src
  if(!src?.startsWith('data:image/')) return new Paragraph('')
  const img=new Image()
  img.src=src
  await img.decode()
  const ratio=Math.min(1,620/img.naturalWidth,820/img.naturalHeight)
  const width=Math.max(1,Math.round(img.naturalWidth*ratio)),height=Math.max(1,Math.round(img.naturalHeight*ratio))
  const canvas=document.createElement('canvas')
  canvas.width=Math.max(1,Math.min(img.naturalWidth,width*2));canvas.height=Math.max(1,Math.min(img.naturalHeight,height*2))
  canvas.getContext('2d').drawImage(img,0,0,canvas.width,canvas.height)
  const data=canvas.toDataURL()
  canvas.width=canvas.height=0
  return new Paragraph({children:[new ImageRun({type:'png',data,transformation:{width,height}})]})
}

export async function makeDocx(title,doc) {
  const config=[]
  async function blocks(nodes,depth=0,numbering=null) {
    const out=[]
    for(const n of nodes||[]) {
      const kids=n.content||[]
      if(n.type==='paragraph'||n.type==='heading') {
        const level=n.attrs?.level||0
        const rtl=direction(n)==='rtl'
        const line=Number.parseFloat(kids[0]?.marks?.find(m=>m.type==='textStyle')?.attrs?.lineHeight)||1.4
        const align=n.attrs?.textAlign
        // Use logical alignment in bidi paragraphs so Word follows the text direction.
        const alignment=align==='justify'?'both':rtl && (!align || align==='right')?'start':
          rtl && align==='left'?'end':align||'left'
        out.push(new Paragraph({
          heading:level?HeadingLevel['HEADING_'+level]:undefined,
          bidirectional:rtl,alignment,
          spacing:{after:120,before:level?240:0,line:Math.round(240*line)},keepNext:!!level,
          numbering,children:kids.map(child=>run(child,level))
        }))
        numbering=null
      } else if(n.type==='bulletList'||n.type==='orderedList') {
        const reference='list'+config.length
        const level=Math.min(depth,8),ordered=n.type==='orderedList'
        config.push({reference,levels:[{level,format:ordered?LevelFormat.DECIMAL:LevelFormat.BULLET,
          text:ordered?'%'+(level+1)+'.':'•',alignment:AlignmentType.START,start:n.attrs?.start||1,
          style:{paragraph:{indent:{left:720*(level+1),hanging:360}}}}]})
        for(const item of kids) out.push(...await blocks(item.content,depth+1,{reference,level}))
      } else if(n.type==='table') {
        const rows=[]
        for(const row of kids) {
          const cells=[]
          for(const cell of row.content) {
            cells.push(new TableCell({children:await blocks(cell.content),columnSpan:cell.attrs?.colspan||1,
              shading:cell.type==='tableHeader'?{fill:'EEF2F8',type:'clear'}:undefined}))
          }
          rows.push(new TableRow({children:cells,tableHeader:row.content.every(c=>c.type==='tableHeader')}))
        }
        out.push(new Table({rows,width:{size:100,type:WidthType.PERCENTAGE},margins:{top:80,bottom:80,left:100,right:100}}))
      } else if(n.type==='image') out.push(await image(n))
      else if(n.type==='horizontalRule') out.push(new Paragraph({border:{bottom:{color:'808080',space:4,size:6,style:'single'}}}))
      else if(n.type==='codeBlock') out.push(new Paragraph({children:[new TextRun({font:'Consolas',text:kids.map(c=>c.text).join('')})]}))
      else out.push(...await blocks(kids,depth))
    }
    return out
  }
  const children=await blocks(doc.content)
  const word=new Document({title,creator:'Rasmo Explorer',numbering:{config},sections:[{
    properties:{page:{size:{width:12240,height:15840},margin:{top:1440,right:1440,bottom:1440,left:1440}}},children
  }]})
  return Packer.toBase64String(word)
}
